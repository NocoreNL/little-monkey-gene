using System.Text.Json;
using LittleMonkeyGene.Samples.Shop;
using LittleMonkeyGene.Testing.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace LittleMonkeyGene.GraphQL.Tests.Http;

public abstract class InsertTests : HostScenarios
{
    private const string CreateHammer2 = """
        mutation {
          createProduct(input: { name: "Hammer 2", price: 12.5, categoryId: 1 }) {
            id
            product { name price category { name } }
          }
        }
        """;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Insert_answers_the_new_key_and_the_re_read_entity()
    {
        await using var host = await StartHostAsync();

        var response = await host.Client().QueryAsync(CreateHammer2, cancellationToken: Ct);

        response.ErrorList.Should().BeEmpty();
        var payload = response.Data.GetProperty("createProduct");
        var id = payload.GetProperty("id").GetInt32();
        id.Should().BeGreaterThan(50);
        var product = payload.GetProperty("product");
        product.GetProperty("name").GetString().Should().Be("Hammer 2");
        product.GetProperty("price").GetDouble().Should().Be(12.5);
        product.GetProperty("category").GetProperty("name").GetString().Should().Be("Tools");
        (await FindProductAsync(host, id))!.Name.Should().Be("Hammer 2");
    }

    [Fact]
    public async Task Insert_takes_its_input_from_a_variable()
    {
        await using var host = await StartHostAsync();

        var response = await host.Client().QueryAsync(
            "mutation($input: CreateProductInput!) { createProduct(input: $input) { id product { name status discontinued } } }",
            new { input = new { name = "Chisel", price = 4.0, categoryId = 1, status = "ACTIVE", discontinued = true } },
            Ct);

        response.ErrorList.Should().BeEmpty();
        var product = response.Data.GetProperty("createProduct").GetProperty("product");
        product.GetProperty("name").GetString().Should().Be("Chisel");
        product.GetProperty("status").GetString().Should().Be("ACTIVE");
        product.GetProperty("discontinued").GetBoolean().Should().BeTrue();
    }

    [Fact]
    public async Task Validator_rejection_is_INVALID_and_inserts_nothing()
    {
        await using var host = await StartHostAsync();

        var response = await host.Client().QueryAsync(
            """mutation { createProduct(input: { name: "Cheap", price: -1, categoryId: 1 }) { id } }""",
            cancellationToken: Ct);

        response.ErrorCodes.Should().Equal("INVALID");
        response.ErrorList[0].GetProperty("message").GetString().Should().Be("The price cannot be negative.");
        Path(response.ErrorList[0]).Should().Equal("createProduct");
        response.Data.GetProperty("createProduct").ValueKind.Should().Be(JsonValueKind.Null);
        (await CountProductsAsync(host, "Cheap")).Should().Be(0);
    }

    [Fact]
    public async Task Problem_details_reach_the_error_extensions()
    {
        await using var host = await StartHostAsync(
            products: p => p.Validate<NameValidator>(),
            services: s => s.AddScoped<NameValidator>());

        var response = await host.Client().QueryAsync(
            """mutation { createProduct(input: { name: "x", price: 1, categoryId: 1 }) { id } }""",
            cancellationToken: Ct);

        response.ErrorCodes.Should().Equal("INVALID");
        var details = response.ErrorList[0].GetProperty("extensions").GetProperty("details");
        details.EnumerateArray().Select(d => (d.GetProperty("target").GetString(), d.GetProperty("message").GetString()))
            .Should().Equal(("Name", "Too short."), ("Name", "Not a word."));
    }

    [Fact]
    public async Task Generated_key_is_not_in_the_input_type()
    {
        await using var host = await StartHostAsync();

        var response = await host.Client().QueryAsync(
            """mutation { createProduct(input: { id: 99, name: "Keyed", price: 1, categoryId: 1 }) { id } }""",
            cancellationToken: Ct);

        response.ErrorList.Should().NotBeEmpty();
        response.ErrorList[0].GetProperty("message").GetString().Should().Contain("id");
        response.Data.ValueKind.Should().Be(JsonValueKind.Undefined, "a validation error runs nothing");
        (await CountProductsAsync(host, "Keyed")).Should().Be(0);
    }

    [Fact]
    public async Task Explicit_null_for_a_required_property_is_INVALID_ARGUMENT_and_inserts_nothing()
    {
        await using var host = await StartHostAsync();

        var response = await host.Client().QueryAsync(
            """mutation { createProduct(input: { name: null, price: 1, categoryId: 1 }) { id } }""",
            cancellationToken: Ct);

        response.ErrorCodes.Should().Equal("INVALID_ARGUMENT");
        response.ErrorList[0].GetProperty("message").GetString().Should().Contain("'name'");
        response.Data.GetProperty("createProduct").ValueKind.Should().Be(JsonValueKind.Null);
        host.Commands.Should().BeEmpty("nothing reached the database");
    }

    [Fact]
    public async Task Tenant_stamp_gives_the_new_product_the_callers_tenant()
    {
        await using var host = await StartHostAsync();

        var response = await host.Client(tenant: "2").QueryAsync(CreateHammer2, cancellationToken: Ct);

        response.ErrorList.Should().BeEmpty();
        var id = response.Data.GetProperty("createProduct").GetProperty("id").GetInt32();
        (await FindProductAsync(host, id))!.TenantId.Should().Be(2);
    }

    [Fact]
    public async Task Product_for_another_tenant_is_INVALID()
    {
        await using var host = await StartHostAsync();

        var response = await host.Client(tenant: "1").QueryAsync(
            """mutation { createProduct(input: { name: "Smuggled", price: 1, categoryId: 1, tenantId: 2 }) { id } }""",
            cancellationToken: Ct);

        response.ErrorCodes.Should().Equal("INVALID");
        response.ErrorList[0].GetProperty("message").GetString().Should().Be("A product can only be added to your own tenant.");
        (await CountProductsAsync(host, "Smuggled")).Should().Be(0);
    }

    [Fact]
    public async Task Anonymous_insert_is_AUTH_NOT_AUTHENTICATED()
    {
        await using var host = await StartHostAsync();

        var response = await host.Client(user: null).QueryAsync(CreateHammer2, cancellationToken: Ct);

        response.ErrorCodes.Should().Equal("AUTH_NOT_AUTHENTICATED");
        response.Data.GetProperty("createProduct").ValueKind.Should().Be(JsonValueKind.Null);
        (await CountProductsAsync(host, "Hammer 2")).Should().Be(0);
    }

    [Fact]
    public async Task Duplicate_composite_key_is_CONFLICT_without_database_text()
    {
        await using var host = await StartHostAsync();

        var response = await host.Client().QueryAsync(
            """mutation { createStockLevel(input: { productId: 1, warehouse: "North", quantity: 7 }) { productId warehouse } }""",
            cancellationToken: Ct);

        response.ErrorCodes.Should().Equal("CONFLICT");
        response.ErrorList[0].GetProperty("message").GetString().Should().Be("The change conflicts with data the database holds, such as a duplicate key or a row that still refers to this one.");
        response.ErrorList[0].ToString().Should().NotContainAny("UNIQUE", "StockLevels", "SQLite");
        response.Data.GetProperty("createStockLevel").ValueKind.Should().Be(JsonValueKind.Null);
    }

    [Fact]
    public async Task Stock_for_another_tenants_product_is_INVALID()
    {
        await using var host = await StartHostAsync();

        // The drill is tenant 2's.
        var response = await host.Client(tenant: "1").QueryAsync(
            """mutation { createStockLevel(input: { productId: 3, warehouse: "East", quantity: 1 }) { productId } }""",
            cancellationToken: Ct);

        response.ErrorCodes.Should().Equal("INVALID");
        response.ErrorList[0].GetProperty("message").GetString().Should().Be("The product does not exist.");
        (await CountStockAsync(host, 3, "East")).Should().Be(0);
    }

    [Fact]
    public async Task Stock_for_a_retired_product_is_INVALID()
    {
        await using var host = await StartHostAsync();

        // The rake is tenant 1's, but retired.
        var response = await host.Client(tenant: "1").QueryAsync(
            """mutation { createStockLevel(input: { productId: 50, warehouse: "East", quantity: 1 }) { productId } }""",
            cancellationToken: Ct);

        response.ErrorCodes.Should().Equal("INVALID");
        (await CountStockAsync(host, 50, "East")).Should().Be(0);
    }

    [Fact]
    public async Task Stock_for_an_own_visible_product_is_accepted_with_its_composite_key()
    {
        await using var host = await StartHostAsync();

        var response = await host.Client(tenant: "1").QueryAsync(
            """
            mutation {
              createStockLevel(input: { productId: 2, warehouse: "East", quantity: 9 }) {
                productId warehouse stockLevel { quantity product { name } }
              }
            }
            """,
            cancellationToken: Ct);

        response.ErrorList.Should().BeEmpty();
        var payload = response.Data.GetProperty("createStockLevel");
        payload.GetProperty("productId").GetInt32().Should().Be(2);
        payload.GetProperty("warehouse").GetString().Should().Be("East");
        payload.GetProperty("stockLevel").GetProperty("quantity").GetInt32().Should().Be(9);
        payload.GetProperty("stockLevel").GetProperty("product").GetProperty("name").GetString().Should().Be("Saw");
        (await CountStockAsync(host, 2, "East")).Should().Be(1);
    }

    [Fact]
    public async Task Denied_re_read_nulls_only_the_entity_and_keeps_the_key_and_the_row()
    {
        await using var host = await StartHostAsync(
            categories: c => c.Authorize<ReadTests.DenyAll>(),
            services: s => s.AddScoped<ReadTests.DenyAll>());

        var response = await host.Client().QueryAsync(CreateHammer2, cancellationToken: Ct);

        response.ErrorCodes.Should().Equal("AUTH_NOT_AUTHORIZED");
        Path(response.ErrorList[0]).Should().Equal("createProduct", "product");
        var payload = response.Data.GetProperty("createProduct");
        payload.ValueKind.Should().Be(JsonValueKind.Object, "a committed insert never fails the mutation field");
        payload.GetProperty("product").ValueKind.Should().Be(JsonValueKind.Null);
        var id = payload.GetProperty("id").GetInt32();
        (await FindProductAsync(host, id))!.Name.Should().Be("Hammer 2");
    }

    [Fact]
    public async Task Failing_re_read_is_INTERNAL_on_the_entity_only()
    {
        await using var host = await StartHostAsync(
            categories: c => c.Authorize<Throwing>(),
            services: s => s.AddScoped<Throwing>());

        var response = await host.Client().QueryAsync(CreateHammer2, cancellationToken: Ct);

        response.ErrorCodes.Should().Equal("INTERNAL");
        Path(response.ErrorList[0]).Should().Equal("createProduct", "product");
        response.ErrorList[0].GetProperty("message").GetString().Should().NotContain("thrown by the test");
        var payload = response.Data.GetProperty("createProduct");
        payload.GetProperty("product").ValueKind.Should().Be(JsonValueKind.Null);
        (await FindProductAsync(host, payload.GetProperty("id").GetInt32())).Should().NotBeNull();
    }

    [Fact]
    public async Task New_entity_the_caller_cannot_see_reads_as_null_without_an_error()
    {
        await using var host = await StartHostAsync();

        var response = await host.Client().QueryAsync(
            """mutation { createProduct(input: { name: "Old", price: 1, categoryId: 1, status: RETIRED }) { id product { name } } }""",
            cancellationToken: Ct);

        response.ErrorList.Should().BeEmpty();
        var payload = response.Data.GetProperty("createProduct");
        payload.GetProperty("product").ValueKind.Should().Be(JsonValueKind.Null);
        (await FindProductAsync(host, payload.GetProperty("id").GetInt32()))!.Status.Should().Be(ProductStatus.Retired);
    }

    [Fact]
    public async Task After_commit_hook_that_throws_is_logged_once_and_the_mutation_still_succeeds()
    {
        await using var host = await StartHostAsync(
            products: p => p.AfterInsertCommitted<ThrowingAfterCommit>(),
            services: s => s.AddScoped<ThrowingAfterCommit>());

        var response = await host.Client().QueryAsync(CreateHammer2, cancellationToken: Ct);

        response.ErrorList.Should().BeEmpty();
        var id = response.Data.GetProperty("createProduct").GetProperty("id").GetInt32();
        (await FindProductAsync(host, id))!.Name.Should().Be("Hammer 2");
        host.Logs.Entries.Where(r => r.Level == LogLevel.Error && r.Message.Contains("After-commit hook ThrowingAfterCommit failed", StringComparison.Ordinal))
            .Should().ContainSingle()
            .Which.Category.Should().Be("LittleMonkeyGene");
    }

    [Fact]
    public async Task Payload_selection_too_deep_is_refused_before_inserting()
    {
        await using var host = await StartHostAsync(options: o => o.MaxSelectionDepth = 1);

        var response = await host.Client().QueryAsync(
            """
            mutation {
              createProduct(input: { name: "Deep", price: 1, categoryId: 1 }) {
                id product { category { products { name } } }
              }
            }
            """,
            cancellationToken: Ct);

        response.ErrorCodes.Should().Equal("INVALID_ARGUMENT");
        response.ErrorList[0].GetProperty("message").GetString().Should().Contain("category/products");
        Path(response.ErrorList[0]).Should().Equal("createProduct");
        response.Data.GetProperty("createProduct").ValueKind.Should().Be(JsonValueKind.Null);
        (await CountProductsAsync(host, "Deep")).Should().Be(0);
    }

    [Fact]
    public async Task Re_read_over_the_request_cap_nulls_only_the_entity()
    {
        await using var host = await StartHostAsync(options: o =>
        {
            o.PageSize = 1;
            o.MaxEntitiesPerField = 1;
            o.MaxEntitiesPerRequest = 1;
        });

        // The first re-read answers the request's one entity; the second insert commits, its re-read is refused.
        var response = await host.Client().QueryAsync(
            """
            mutation {
              a: createProduct(input: { name: "First", price: 1, categoryId: 1 }) { id product { name } }
              b: createProduct(input: { name: "Second", price: 1, categoryId: 1 }) { id product { name } }
            }
            """,
            cancellationToken: Ct);

        response.ErrorCodes.Should().Equal("INVALID_ARGUMENT");
        Path(response.ErrorList[0]).Should().Equal("b", "product");
        response.Data.GetProperty("a").GetProperty("product").GetProperty("name").GetString().Should().Be("First");
        var b = response.Data.GetProperty("b");
        b.ValueKind.Should().Be(JsonValueKind.Object, "a committed insert never fails the mutation field");
        b.GetProperty("product").ValueKind.Should().Be(JsonValueKind.Null);
        (await FindProductAsync(host, b.GetProperty("id").GetInt32()))!.Name.Should().Be("Second");
    }

    [Fact]
    public async Task Mutations_of_one_request_run_in_order_each_with_its_re_read()
    {
        await using var host = await StartHostAsync();

        var response = await host.Client().QueryAsync(
            """
            mutation {
              a: createProduct(input: { name: "First", price: 1, categoryId: 1 }) { id product { name } }
              b: createProduct(input: { name: "Second", price: -1, categoryId: 1 }) { id }
              c: createProduct(input: { name: "Third", price: 1, categoryId: 2 }) { id product { name category { name } } }
            }
            """,
            cancellationToken: Ct);

        response.ErrorCodes.Should().Equal("INVALID");
        Path(response.ErrorList[0]).Should().Equal("b");
        var a = response.Data.GetProperty("a");
        var c = response.Data.GetProperty("c");
        a.GetProperty("product").GetProperty("name").GetString().Should().Be("First");
        c.GetProperty("product").GetProperty("category").GetProperty("name").GetString().Should().Be("Garden");
        c.GetProperty("id").GetInt32().Should().BeGreaterThan(a.GetProperty("id").GetInt32());
    }

    [Fact]
    public async Task Entity_types_get_an_insert_mutation_with_input_and_payload_types()
    {
        await using var host = await StartHostAsync();

        var response = await host.Client().QueryAsync(
            """
            {
              mutation: __type(name: "Mutation") { fields { name } }
              input: __type(name: "CreateProductInput") { inputFields { name type { kind name } } }
              payload: __type(name: "CreateStockLevelPayload") { fields { name type { kind name ofType { name } } } }
            }
            """,
            cancellationToken: Ct);

        response.ErrorList.Should().BeEmpty();
        response.Data.GetProperty("mutation").GetProperty("fields").EnumerateArray().Select(f => f.GetProperty("name").GetString())
            .Should().Equal("createCategory", "updateCategory", "deleteCategory", "createProduct", "updateProduct", "deleteProduct", "createStockLevel", "updateStockLevel", "deleteStockLevel", "createSupplier", "updateSupplier", "deleteSupplier", "archiveDiscontinuedProducts", "discontinueProduct", "restockAll");
        var inputs = response.Data.GetProperty("input").GetProperty("inputFields").EnumerateArray()
            .ToDictionary(f => f.GetProperty("name").GetString()!, f => f.GetProperty("type"));
        inputs.Keys.Should().NotContain("id").And.Contain(["name", "price", "status", "tenantId", "categoryId"]);
        inputs["price"].GetProperty("kind").GetString().Should().Be("SCALAR", "left out, a property keeps its default");
        response.Data.GetProperty("payload").GetProperty("fields").EnumerateArray()
            .Select(f => (f.GetProperty("name").GetString(), f.GetProperty("type").GetProperty("kind").GetString()))
            .Should().Equal(("productId", "NON_NULL"), ("warehouse", "NON_NULL"), ("stockLevel", "OBJECT"));
    }

    private static IReadOnlyList<string> Path(JsonElement error)
        => [.. error.GetProperty("path").EnumerateArray().Select(p => p.ToString())];

    private static async Task<Product?> FindProductAsync(GraphQLTestHost host, int id)
    {
        await using var scope = host.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<ShopContext>().Products.AsNoTracking().SingleOrDefaultAsync(p => p.Id == id, Ct);
    }

    private static async Task<int> CountProductsAsync(GraphQLTestHost host, string name)
    {
        await using var scope = host.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<ShopContext>().Products.CountAsync(p => p.Name == name, Ct);
    }

    private static async Task<int> CountStockAsync(GraphQLTestHost host, int productId, string warehouse)
    {
        await using var scope = host.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<ShopContext>().StockLevels
            .CountAsync(s => s.ProductId == productId && s.Warehouse == warehouse, Ct);
    }

    /// <summary>
    /// Refuses short product names with a message per problem.
    /// </summary>
    public sealed class NameValidator : IValidate<Product>
    {
        public ValueTask<HookResult> Validate(Product item, WriteContext<Product> context)
            => item.Name.Length < 2
                ? HookResult.Reject(new Problem(
                    ProblemKind.Invalid,
                    "The product is not valid.",
                    new Dictionary<string, string[]> { ["Name"] = ["Too short.", "Not a word."] }))
                : HookResult.Continue;
    }

    /// <summary>
    /// Fails after every committed insert of a product, standing in for a side effect (a message, a mail) that fails.
    /// </summary>
    public sealed class ThrowingAfterCommit : IAfterInsertCommitted<Product>
    {
        public ValueTask AfterInsertCommitted(Product item, WriteContext<Product> context)
            => throw new InvalidOperationException("The side effect failed.");
    }

    /// <summary>
    /// A read authorizer of categories that fails.
    /// </summary>
    public sealed class Throwing : IAuthorize<Category>
    {
        public ValueTask<HookResult> Authorize(AuthorizeContext context)
            => throw new InvalidOperationException("thrown by the test");
    }
}

/// <summary>
/// <see cref="InsertTests"/> on the Microsoft container, with the plain context registration.
/// </summary>
public sealed class MicrosoftInsertTests : InsertTests
{
    protected override TestContainer Container => TestContainer.Microsoft;
}
