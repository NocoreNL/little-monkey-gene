using System.Text.Json;
using LittleMonkeyGene.Samples.Shop;
using Microsoft.EntityFrameworkCore;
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
/// Refuses a negative stock, so that a restock by a negative quantity fails at the stock level that would go below
/// zero, after the levels before it were written.
/// </summary>
public sealed class NoNegativeStock : IValidate<StockLevel>
{
    public ValueTask<HookResult> Validate(StockLevel item, WriteContext<StockLevel> context)
        => item.Quantity < 0
            ? HookResult.Reject(ProblemKind.Invalid, "A stock cannot be negative.")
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
        await using var host = await StartHostAsync(stockLevels: s => s.Validate<NoNegativeStock>(), services: s => s.AddScoped<NoNegativeStock>());

        // a fails at the hammer's empty South stock after it may have written other levels; b and c must see none of
        // a's writes, and each commits on its own.
        var response = await host.Client().QueryAsync(
            """
            mutation {
              a: restockAll(input: { quantity: -1 })
              b: restockAll(input: { quantity: 2 })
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
            ("1", "North", 8), ("1", "South", 3), ("2", "North", 6), ("3", "North", 2), ("4", "South", 8), ("50", "South", 4));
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

    private Task<GraphQLTestHost> StartRenameSupplierAsync()
        => StartHostAsync(
            services: s => s.AddScoped<RenameSupplier>(),
            model: m => m.BoundAction<RenameSupplier, Supplier, RenameSupplierArgs, Supplier>("Rename"),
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
