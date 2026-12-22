using System.Text.Json;
using System.Text.RegularExpressions;
using LittleMonkeyGene.Samples.Shop;
using LittleMonkeyGene.Testing;
using LittleMonkeyGene.Testing.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.DependencyInjection;

namespace LittleMonkeyGene.GraphQL.Tests.Http;

public sealed record RenameSupplierArgs(string Name);

/// <summary>
/// A test-host action bound to <see cref="Supplier"/>, an entity type with a concurrency token: it renames the supplier
/// it is bound to through the tracked target, a direct write saved at the commit.
/// </summary>
public sealed class RenameSupplier : IBoundAction<Supplier, RenameSupplierArgs, Supplier>
{
    public ValueTask<ApiResult<Supplier>> InvokeAsync(Supplier entity, RenameSupplierArgs args, ActionContext context, CancellationToken cancellationToken)
    {
        entity.Name = args.Name;
        return ValueTask.FromResult<ApiResult<Supplier>>(entity);
    }
}

/// <summary>
/// A test-host action bound to the products the caller sees: it marks each of them with a "!" through the tracked
/// collection and returns them, an entity-list result.
/// </summary>
public sealed class Exclaim : ICollectionAction<Product, NoArgs, IReadOnlyList<Product>>
{
    public ValueTask<ApiResult<IReadOnlyList<Product>>> InvokeAsync(IQueryable<Product> entities, NoArgs args, ActionContext context, CancellationToken cancellationToken)
    {
        var products = entities.OrderBy(p => p.Id).ToList();
        foreach (var product in products)
        {
            product.Name += "!";
        }

        return ValueTask.FromResult<ApiResult<IReadOnlyList<Product>>>(products);
    }
}

/// <summary>
/// Hides every category, so that a navigation to one must come back null.
/// </summary>
public sealed class HideAllCategories : IFilter<Category>
{
    public System.Linq.Expressions.Expression<Func<Category, bool>> Filter(ReadContext context) => _ => false;
}

/// <summary>
/// Makes the model auto-include a product's category, which EF would then load with every query of products, past
/// the category's filters; on SQL Server it keeps the test database's key sequences.
/// </summary>
public sealed class AutoIncludeCategoryCustomizer(ModelCustomizerDependencies dependencies) : RelationalModelCustomizer(dependencies)
{
    public override void Customize(ModelBuilder modelBuilder, DbContext context)
    {
        base.Customize(modelBuilder, context);
        modelBuilder.Entity<Product>().Navigation(p => p.Category).AutoInclude();
        if (context.Database.IsSqlServer())
        {
            SqlServerModelBuilderExtensions.UseKeySequences(modelBuilder);
        }
    }
}

/// <summary>
/// Denies every read of categories, a refusal of the caller, so that a selection that reaches a category is a problem.
/// </summary>
public sealed class DenyCategoryReads : IAuthorize<Category>
{
    public ValueTask<HookResult> Authorize(AuthorizeContext context)
        => context.Operation == Operation.Read
            ? HookResult.Reject(ProblemKind.Forbidden, "No reading categories.")
            : HookResult.Continue;
}

/// <summary>
/// Faults on every read of categories, a server fault rather than a refusal, so that a read that reaches a category
/// fails.
/// </summary>
public sealed class CategoryReadFault : IAuthorize<Category>
{
    public ValueTask<HookResult> Authorize(AuthorizeContext context)
        => context.Operation == Operation.Read
            ? throw new InvalidOperationException("The category store is down.")
            : ValueTask.FromResult(HookResult.Continue);
}

/// <summary>
/// Lets everyone but bob rename suppliers: an operation authorizer that refuses one signed-in user.
/// </summary>
public sealed class NoRenameForBob : IAuthorize<RenameSupplier>
{
    public ValueTask<HookResult> Authorize(AuthorizeContext context)
        => context.User.Identity?.Name == "bob"
            ? HookResult.Reject(ProblemKind.Forbidden, "Bob may not rename suppliers.")
            : HookResult.Continue;
}

/// <summary>
/// Refuses a South stock above 2, so that a restock by more than 2 fails at the hammer's empty South stock, after the
/// levels before it were written. (A restock cannot go negative: <see cref="RestockArgs"/> refuses a quantity that is
/// not positive.)
/// </summary>
public sealed class SouthStockCap : IValidate<StockLevel>
{
    public ValueTask<HookResult> Validate(StockLevel item, WriteContext<StockLevel> context)
        => item.Warehouse == "South" && item.Quantity > 2
            ? HookResult.Reject(ProblemKind.Invalid, "A South stock cannot be above 2.")
            : HookResult.Continue;
}

public abstract class ActionFieldTests : HostScenarios
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Discontinue_through_the_mutation()
    {
        await using var host = await StartHostAsync();

        var response = await host.Client().QueryAsync(
            """mutation { discontinueProduct(input: { id: 1, reason: "old" }) { id discontinued category { name } } }""",
            cancellationToken: Ct);

        response.ErrorList.Should().BeEmpty();
        var product = response.Data.GetProperty("discontinueProduct");
        product.GetProperty("id").GetInt32().Should().Be(1);
        product.GetProperty("discontinued").GetBoolean().Should().BeTrue();
        product.GetProperty("category").GetProperty("name").GetString().Should().Be("Tools");
        (await ProductAsync(host, 1)).Discontinued.Should().BeTrue();
    }

    [Fact]
    public async Task Discontinue_refusal_of_the_body_is_INVALID()
    {
        await using var host = await StartHostAsync();

        var response = await host.Client().QueryAsync(
            """mutation { discontinueProduct(input: { id: 1, reason: " " }) { id } }""",
            cancellationToken: Ct);

        response.ErrorCodes.Should().Equal("INVALID");
        response.ErrorList[0].GetProperty("message").GetString().Should().Be("Give a reason to discontinue the product.");
        Path(response.ErrorList[0]).Should().Equal("discontinueProduct");
        response.Data.GetProperty("discontinueProduct").ValueKind.Should().Be(JsonValueKind.Null);
        (await ProductAsync(host, 1)).Discontinued.Should().BeFalse();
    }

    [Theory]
    [InlineData(4)]
    [InlineData(99)]
    public async Task Discontinue_of_a_hidden_product_is_NOT_FOUND(int id)
    {
        await using var host = await StartHostAsync();

        var response = await host.Client().QueryAsync(
            $$"""mutation { discontinueProduct(input: { id: {{id}}, reason: "old" }) { id } }""",
            cancellationToken: Ct);

        response.ErrorCodes.Should().Equal("NOT_FOUND");
        response.Data.GetProperty("discontinueProduct").ValueKind.Should().Be(JsonValueKind.Null);
    }

    [Fact]
    public async Task Discontinue_takes_its_input_from_a_variable()
    {
        await using var host = await StartHostAsync();

        var response = await host.Client().QueryAsync(
            "mutation($input: DiscontinueProductInput!) { discontinueProduct(input: $input) { name discontinued } }",
            new { input = new { id = 1, reason = "old" } },
            Ct);

        response.ErrorList.Should().BeEmpty();
        response.Data.GetProperty("discontinueProduct").GetProperty("discontinued").GetBoolean().Should().BeTrue();
    }

    [Fact]
    public async Task Too_deep_selection_is_refused_before_the_action_runs()
    {
        await using var host = await StartHostAsync(options: o => o.MaxSelectionDepth = 1);

        var response = await host.Client().QueryAsync(
            """mutation { discontinueProduct(input: { id: 1, reason: "old" }) { category { products { name } } } }""",
            cancellationToken: Ct);

        response.ErrorCodes.Should().Equal("INVALID_ARGUMENT");
        response.Data.GetProperty("discontinueProduct").ValueKind.Should().Be(JsonValueKind.Null);
        (await ProductAsync(host, 1)).Discontinued.Should().BeFalse();
    }

    [Fact]
    public async Task Update_of_discontinued_is_refused_by_the_hook()
    {
        await using var host = await StartHostAsync();

        var response = await host.Client().QueryAsync(
            """mutation { updateProduct(input: { id: 1, discontinued: true }) { id } }""",
            cancellationToken: Ct);

        response.ErrorCodes.Should().Equal("AUTH_NOT_AUTHORIZED");
        response.ErrorList[0].GetProperty("message").GetString().Should().Be("A product is discontinued through the Discontinue action only.");
        response.Data.GetProperty("updateProduct").ValueKind.Should().Be(JsonValueKind.Null);
        (await ProductAsync(host, 1)).Discontinued.Should().BeFalse();
    }

    [Fact]
    public async Task Archive_returns_count()
    {
        await using var host = await StartHostAsync();

        var response = await host.Client().QueryAsync("mutation { archiveDiscontinuedProducts }", cancellationToken: Ct);

        // Tenant 1 sees the hammer and the discontinued saw; the retired rake is hidden.
        response.ErrorList.Should().BeEmpty();
        response.Data.GetProperty("archiveDiscontinuedProducts").GetInt32().Should().Be(1);
        await using var scope = host.Services.CreateAsyncScope();
        var ids = await scope.ServiceProvider.GetRequiredService<ShopContext>().Products.Select(p => p.Id).ToListAsync(Ct);
        ids.Should().NotContain(2).And.Contain([1, 3, 4, 50]);
    }

    [Fact]
    public async Task Restock_returns_true()
    {
        await using var host = await StartHostAsync();

        var response = await host.Client().QueryAsync("mutation { restockAll(input: { quantity: 2 }) }", cancellationToken: Ct);

        // Only the stock levels of the products tenant 1 sees.
        response.ErrorList.Should().BeEmpty();
        response.Data.GetProperty("restockAll").GetBoolean().Should().BeTrue();
        (await StockAsync(host)).Should().Equal(
            ("1", "North", 7), ("1", "South", 2), ("2", "North", 5), ("3", "North", 2), ("4", "South", 8), ("50", "South", 4));
    }

    [Fact]
    public async Task Argument_exception_of_the_generated_args_record_is_INVALID_ARGUMENT_with_its_message()
    {
        // RestockArgs refuses a quantity that is not positive in its constructor; the sample's table is generated, so
        // the refusal is a bad argument and the client reads the record's own message.
        await using var host = await StartHostAsync();
        var before = await StockAsync(host);

        var response = await host.Client().QueryAsync("mutation { restockAll(input: { quantity: 0 }) }", cancellationToken: Ct);

        response.ErrorCodes.Should().Equal("INVALID_ARGUMENT");
        response.ErrorList[0].GetProperty("message").GetString().Should().Be("Quantity must be positive. (Parameter 'Quantity')");
        response.Data.GetProperty("restockAll").ValueKind.Should().Be(JsonValueKind.Null);
        (await StockAsync(host)).Should().Equal(before);
    }

    [Fact]
    public async Task Stale_concurrency_token_is_PRECONDITION_FAILED()
    {
        await using var host = await StartRenameSupplierAsync();
        var client = host.Client();
        var stale = await SupplierTokenAsync(client);
        await using (var scope = host.Services.CreateAsyncScope())
        {
            // Someone else changes the supplier.
            await scope.ServiceProvider.GetRequiredService<ShopContext>().Suppliers
                .Where(s => s.Code == "A/B")
                .ExecuteUpdateAsync(u => u.SetProperty(s => EF.Property<Guid>(s, SupplierVersionStamp.VersionProperty), Guid.NewGuid()), Ct);
        }

        var response = await client.QueryAsync(
            "mutation($token: String) { renameSupplier(input: { code: \"A/B\", name: \"Renamed\", concurrencyToken: $token }) { name } }",
            new { token = stale },
            Ct);

        response.ErrorCodes.Should().Equal("PRECONDITION_FAILED");
        response.ErrorList[0].GetProperty("message").GetString().Should().Be("The entity was changed by someone else since it was read.");
        Path(response.ErrorList[0]).Should().Equal("renameSupplier");
        response.Data.GetProperty("renameSupplier").ValueKind.Should().Be(JsonValueKind.Null);
        (await SupplierNameAsync(host)).Should().Be("Slash Supplies");
    }

    [Fact]
    public async Task Current_concurrency_token_renames()
    {
        await using var host = await StartRenameSupplierAsync();
        var client = host.Client();
        var token = await SupplierTokenAsync(client);

        var response = await client.QueryAsync(
            "mutation($token: String) { renameSupplier(input: { code: \"A/B\", name: \"Renamed\", concurrencyToken: $token }) { code name } }",
            new { token },
            Ct);

        response.ErrorList.Should().BeEmpty();
        response.Data.GetProperty("renameSupplier").GetProperty("name").GetString().Should().Be("Renamed");
        (await SupplierNameAsync(host)).Should().Be("Renamed");
    }

    [Fact]
    public async Task Token_not_issued_by_the_service_is_INVALID_ARGUMENT()
    {
        await using var host = await StartRenameSupplierAsync();

        var response = await host.Client().QueryAsync(
            """mutation { renameSupplier(input: { code: "A/B", name: "Renamed", concurrencyToken: "nonsense" }) { name } }""",
            cancellationToken: Ct);

        response.ErrorCodes.Should().Equal("INVALID_ARGUMENT");
        (await SupplierNameAsync(host)).Should().Be("Slash Supplies");
    }

    [Fact]
    public async Task Aliased_actions_run_as_separate_units()
    {
        await using var host = await StartHostAsync(stockLevels: s => s.Validate<SouthStockCap>(), services: s => s.AddScoped<SouthStockCap>());

        // a fails at the hammer's empty South stock, which it would raise above 2 (its unit rolls back, the hammer's
        // North stock included); b and c each run as a unit of their own.
        // The totals prove that no tracked change of a carries over into b or c and that b and c both committed (c
        // builds on b's committed write).
        var response = await host.Client().QueryAsync(
            """
            mutation {
              a: restockAll(input: { quantity: 3 })
              b: restockAll(input: { quantity: 1 })
              c: restockAll(input: { quantity: 1 })
            }
            """,
            cancellationToken: Ct);

        response.ErrorCodes.Should().Equal("INVALID");
        Path(response.ErrorList[0]).Should().Equal("a");
        response.Data.GetProperty("a").ValueKind.Should().Be(JsonValueKind.Null);
        response.Data.GetProperty("b").GetBoolean().Should().BeTrue();
        response.Data.GetProperty("c").GetBoolean().Should().BeTrue();
        (await StockAsync(host)).Should().Equal(
            ("1", "North", 7), ("1", "South", 2), ("2", "North", 5), ("3", "North", 2), ("4", "South", 8), ("50", "South", 4));
    }

    [Fact]
    public async Task Failed_action_does_not_fail_other_fields()
    {
        await using var host = await StartHostAsync();

        var response = await host.Client().QueryAsync(
            """
            mutation {
              discontinueProduct(input: { id: 1, reason: " " }) { id }
              updateProduct(input: { id: 1, name: "Claw hammer" }) { product { name } }
              restockAll(input: { quantity: 1 })
            }
            """,
            cancellationToken: Ct);

        response.ErrorCodes.Should().Equal("INVALID");
        Path(response.ErrorList[0]).Should().Equal("discontinueProduct");
        response.Data.GetProperty("discontinueProduct").ValueKind.Should().Be(JsonValueKind.Null);
        response.Data.GetProperty("updateProduct").GetProperty("product").GetProperty("name").GetString().Should().Be("Claw hammer");
        response.Data.GetProperty("restockAll").GetBoolean().Should().BeTrue();
        var hammer = await ProductAsync(host, 1);
        hammer.Name.Should().Be("Claw hammer");
        hammer.Discontinued.Should().BeFalse();
    }

    [Fact]
    public async Task Committed_entity_over_the_field_cap_is_answered_with_an_error()
    {
        await using var host = await StartHostAsync(options: o =>
        {
            o.PageSize = 1;
            o.MaxEntitiesPerField = 1;
        });

        // The Tools category has two products tenant 1 sees, so the selection loads four entities.
        var response = await host.Client().QueryAsync(
            """mutation { discontinueProduct(input: { id: 1, reason: "old" }) { id discontinued category { products { name } } } }""",
            cancellationToken: Ct);

        response.ErrorCodes.Should().Equal("INVALID");
        response.ErrorList[0].GetProperty("message").GetString().Should().Be(
            "The action Discontinue has committed, but its selection could not be read in full: "
            + "The selection loads more than 1 entities, the most one root field may load; select fewer nested lists or ask for fewer with 'first'.");
        Path(response.ErrorList[0]).Should().Equal("discontinueProduct");
        var product = response.Data.GetProperty("discontinueProduct");
        product.GetProperty("id").GetInt32().Should().Be(1);
        product.GetProperty("discontinued").GetBoolean().Should().BeTrue();
        product.GetProperty("category").ValueKind.Should().Be(JsonValueKind.Null);
        (await ProductAsync(host, 1)).Discontinued.Should().BeTrue();
    }

    [Fact]
    public async Task Committed_entity_does_not_answer_an_auto_included_hidden_navigation()
    {
        await using var host = await StartHostAsync(
            categories: c => c.Filter<HideAllCategories>(),
            services: s => s.AddScoped<HideAllCategories>(),
            options: o =>
            {
                o.PageSize = 2;
                o.MaxEntitiesPerField = 2;
            },
            database: o => o.ReplaceService<IModelCustomizer, AutoIncludeCategoryCustomizer>());

        // The hammer and its two stock levels are three entities, so the selection cannot be read in full; the
        // committed entity answers instead, and its hidden category must not come with it.
        var response = await host.Client().QueryAsync(
            """mutation { discontinueProduct(input: { id: 1, reason: "old" }) { id stockLevels { warehouse } category { name } } }""",
            cancellationToken: Ct);

        response.ErrorCodes.Should().Equal("INVALID");
        response.ErrorList[0].GetProperty("message").GetString().Should().StartWith(
            "The action Discontinue has committed, but its selection could not be read in full");
        var product = response.Data.GetProperty("discontinueProduct");
        product.GetProperty("id").GetInt32().Should().Be(1);
        product.GetProperty("category").ValueKind.Should().Be(JsonValueKind.Null);
    }

    [Fact]
    public async Task Committed_entity_with_navigations_is_read_once_after_the_commit()
    {
        await using var host = await StartHostAsync();

        var response = await host.Client().QueryAsync(
            """mutation { discontinueProduct(input: { id: 1, reason: "old" }) { id category { name } } }""",
            cancellationToken: Ct);

        response.ErrorList.Should().BeEmpty();
        response.Data.GetProperty("discontinueProduct").GetProperty("category").GetProperty("name").GetString().Should().Be("Tools");
        var commands = host.Commands.ToList();
        var update = commands.FindLastIndex(c => c.Contains("UPDATE", StringComparison.Ordinal));
        update.Should().BeGreaterThanOrEqualTo(0);
        commands.Skip(update + 1).Where(c => Regex.IsMatch(c, SqlPatterns.IdentifierPattern("Products")))
            .Should().ContainSingle("Core reads the committed product once, with the field's selection");
    }

    [Fact]
    public async Task Committed_entity_whose_navigation_is_denied_is_answered_with_an_error()
    {
        await using var host = await StartHostAsync(
            categories: c => c.Authorize<DenyCategoryReads>(),
            services: s => s.AddScoped<DenyCategoryReads>());

        var response = await host.Client().QueryAsync(
            """mutation { discontinueProduct(input: { id: 1, reason: "old" }) { id discontinued category { name } } }""",
            cancellationToken: Ct);

        response.ErrorCodes.Should().Equal("INVALID");
        response.ErrorList[0].GetProperty("message").GetString().Should().Be(
            "The action Discontinue has committed, but its selection could not be read in full: No reading categories.");
        Path(response.ErrorList[0]).Should().Equal("discontinueProduct");
        var product = response.Data.GetProperty("discontinueProduct");
        product.GetProperty("id").GetInt32().Should().Be(1);
        product.GetProperty("discontinued").GetBoolean().Should().BeTrue();
        product.GetProperty("category").ValueKind.Should().Be(JsonValueKind.Null);
        (await ProductAsync(host, 1)).Discontinued.Should().BeTrue();
    }

    [Fact]
    public async Task Committed_entity_whose_selected_read_faults_fails_the_field()
    {
        await using var host = await StartHostAsync(
            categories: c => c.Authorize<CategoryReadFault>(),
            services: s => s.AddScoped<CategoryReadFault>());

        var response = await host.Client().QueryAsync(
            """mutation { discontinueProduct(input: { id: 1, reason: "old" }) { id category { name } } }""",
            cancellationToken: Ct);

        // A server fault is not a problem of the selection: the field fails, though the action has committed.
        response.ErrorCodes.Should().Equal("INTERNAL");
        Path(response.ErrorList[0]).Should().Equal("discontinueProduct");
        response.Data.GetProperty("discontinueProduct").ValueKind.Should().Be(JsonValueKind.Null);
        (await ProductAsync(host, 1)).Discontinued.Should().BeTrue();
    }

    [Fact]
    public async Task Committed_entity_list_over_the_field_cap_is_answered_with_an_error()
    {
        await using var host = await StartHostAsync(
            options: o =>
            {
                o.PageSize = 2;
                o.MaxEntitiesPerField = 2;
            },
            services: s => s.AddScoped<Exclaim>(),
            model: m => m.CollectionAction<Exclaim, Product, NoArgs, IReadOnlyList<Product>>("Exclaim"),
            operations: [new OperationEntry<NoArgs>("Exclaim", typeof(Exclaim), typeof(Product), [], [], false, _ => NoArgs.Value)]);

        // Tenant 1 sees the hammer and the saw; with their categories the selection loads four entities.
        var response = await host.Client().QueryAsync("mutation { exclaimProducts { name category { name } } }", cancellationToken: Ct);

        response.ErrorCodes.Should().Equal("INVALID");
        response.ErrorList[0].GetProperty("message").GetString().Should().StartWith(
            "The action Exclaim has committed, but its selection could not be read in full: The selection loads more than 2 entities");
        Path(response.ErrorList[0]).Should().Equal("exclaimProducts");
        var products = response.Data.GetProperty("exclaimProducts").EnumerateArray().ToList();
        products.Select(p => p.GetProperty("name").GetString()).Should().Equal("Hammer!", "Saw!");
        products.Should().AllSatisfy(p => p.GetProperty("category").ValueKind.Should().Be(JsonValueKind.Null));
        (await ProductAsync(host, 1)).Name.Should().Be("Hammer!");
        (await ProductAsync(host, 2)).Name.Should().Be("Saw!");
    }

    [Fact]
    public async Task Committed_empty_list_with_a_denied_navigation_answers_no_error()
    {
        // Nothing is read with the selection, so a navigated type the caller may not read answers no error.
        await using var host = await StartHostAsync(
            categories: c => c.Authorize<DenyCategoryReads>(),
            services: s => s.AddScoped<Exclaim>().AddScoped<DenyCategoryReads>(),
            model: m => m.CollectionAction<Exclaim, Product, NoArgs, IReadOnlyList<Product>>("Exclaim"),
            operations: [new OperationEntry<NoArgs>("Exclaim", typeof(Exclaim), typeof(Product), [], [], false, _ => NoArgs.Value)]);

        // Tenant 99 sees no products.
        var response = await host.Client(tenant: "99").QueryAsync("mutation { exclaimProducts { name category { name } } }", cancellationToken: Ct);

        response.ErrorList.Should().BeEmpty();
        response.Data.GetProperty("exclaimProducts").GetArrayLength().Should().Be(0);
    }

    [Fact]
    public async Task Forbidden_signed_in_caller_is_AUTH_NOT_AUTHORIZED()
    {
        await using var host = await StartRenameSupplierAsync(forBob: true);

        var response = await host.Client(user: "bob").QueryAsync(
            """mutation { renameSupplier(input: { code: "A/B", name: "Renamed" }) { name } }""",
            cancellationToken: Ct);

        response.ErrorCodes.Should().Equal("AUTH_NOT_AUTHORIZED");
        response.ErrorList[0].GetProperty("message").GetString().Should().Be("Bob may not rename suppliers.");
        response.Data.GetProperty("renameSupplier").ValueKind.Should().Be(JsonValueKind.Null);
        (await SupplierNameAsync(host)).Should().Be("Slash Supplies");
    }

    [Theory]
    [InlineData("""mutation { discontinueProduct(input: { id: 1, reason: "old" }) { id } }""", "discontinueProduct")]
    [InlineData("mutation { archiveDiscontinuedProducts }", "archiveDiscontinuedProducts")]
    public async Task Anonymous_caller_is_AUTH_NOT_AUTHENTICATED(string mutation, string field)
    {
        await using var host = await StartHostAsync();

        var response = await host.Client(user: null).QueryAsync(mutation, cancellationToken: Ct);

        response.ErrorCodes.Should().Equal("AUTH_NOT_AUTHENTICATED");
        Path(response.ErrorList[0]).Should().Equal(field);
        response.Data.GetProperty(field).ValueKind.Should().Be(JsonValueKind.Null);
        (await ProductAsync(host, 1)).Discontinued.Should().BeFalse();
        (await ProductAsync(host, 2)).Should().NotBeNull();
    }

    private static IReadOnlyList<string> Path(JsonElement error)
        => [.. error.GetProperty("path").EnumerateArray().Select(p => p.ToString())];

    private static async Task<Product> ProductAsync(GraphQLTestHost host, int id)
    {
        await using var scope = host.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<ShopContext>().Products.AsNoTracking().SingleAsync(p => p.Id == id, Ct);
    }

    private static async Task<List<(string Product, string Warehouse, int Quantity)>> StockAsync(GraphQLTestHost host)
    {
        await using var scope = host.Services.CreateAsyncScope();
        var levels = await scope.ServiceProvider.GetRequiredService<ShopContext>().StockLevels.AsNoTracking().ToListAsync(Ct);
        return levels
            .OrderBy(l => l.ProductId).ThenBy(l => l.Warehouse, StringComparer.Ordinal)
            .Select(l => (l.ProductId.ToString(System.Globalization.CultureInfo.InvariantCulture), l.Warehouse, l.Quantity))
            .ToList();
    }

    private static async Task<string> SupplierNameAsync(GraphQLTestHost host)
    {
        await using var scope = host.Services.CreateAsyncScope();
        return (await scope.ServiceProvider.GetRequiredService<ShopContext>().Suppliers.AsNoTracking().SingleAsync(s => s.Code == "A/B", Ct)).Name;
    }

    private static async Task<string?> SupplierTokenAsync(HttpClient client)
    {
        var read = await client.QueryAsync("""{ supplier(code: "A/B") { concurrencyToken } }""", cancellationToken: Ct);
        read.ErrorList.Should().BeEmpty();
        return read.Data.GetProperty("supplier").GetProperty("concurrencyToken").GetString();
    }

    private Task<GraphQLTestHost> StartRenameSupplierAsync(bool forBob = false)
        => StartHostAsync(
            services: s => s.AddScoped<RenameSupplier>().AddScoped<NoRenameForBob>(),
            model: m => m.BoundAction<RenameSupplier, Supplier, RenameSupplierArgs, Supplier>(
                "Rename",
                op =>
                {
                    if (forBob)
                    {
                        op.Authorize<NoRenameForBob>();
                    }
                }),
            operations:
            [
                new OperationEntry<RenameSupplierArgs>(
                    "Rename",
                    typeof(RenameSupplier),
                    typeof(Supplier),
                    [new ParameterEntry("Name", typeof(string), false, false, null)],
                    [],
                    true,
                    v => new RenameSupplierArgs((string)v["Name"]!)),
            ]);
}

/// <summary>
/// <see cref="ActionFieldTests"/> on the Microsoft container, with the plain context registration.
/// </summary>
public sealed class MicrosoftActionFieldTests : ActionFieldTests
{
    protected override TestContainer Container => TestContainer.Microsoft;
}
