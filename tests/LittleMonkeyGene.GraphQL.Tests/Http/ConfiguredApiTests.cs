using System.Text.Json;
using LittleMonkeyGene.Samples.Shop;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace LittleMonkeyGene.GraphQL.Tests.Http;

/// <summary>
/// A function bound to a stock level, which the configuration makes nested-only.
/// </summary>
public sealed class StockNote : IBoundFunction<StockLevel, NoArgs, string>
{
    public string Invoke(StockLevel entity, NoArgs args, FunctionContext context) => entity.Warehouse;
}

/// <summary>
/// A function over every stock level, which the configuration makes nested-only.
/// </summary>
public sealed class StockTotal : ICollectionFunction<StockLevel, NoArgs, int>
{
    public int Invoke(IQueryable<StockLevel> entities, NoArgs args, FunctionContext context) => entities.Sum(s => s.Quantity);
}

/// <summary>
/// The API configuration over GraphQL: suppliers are hidden, stock levels are nested-only, and a product's
/// replacement is a hidden navigation.
/// </summary>
public sealed class ConfiguredApiTests
{
    private const string TypeRef = "kind name ofType { kind name ofType { kind name ofType { kind name } } }";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Hidden_type_is_not_in_the_schema()
    {
        await using var host = await StartAsync();

        var supplier = await TypeAsync(host, "Supplier");
        var query = await FieldNamesAsync(host, "Query");
        var mutation = await FieldNamesAsync(host, "Mutation");
        var product = await FieldNamesAsync(host, "Product");
        var filter = await InputFieldNamesAsync(host, "ProductFilterInput");
        var sort = await InputFieldNamesAsync(host, "ProductSortInput");

        supplier.ValueKind.Should().Be(JsonValueKind.Null);
        (await TypeAsync(host, "SuppliersConnection")).ValueKind.Should().Be(JsonValueKind.Null);
        (await TypeAsync(host, "SupplierFilterInput")).ValueKind.Should().Be(JsonValueKind.Null);
        (await TypeAsync(host, "CreateSupplierInput")).ValueKind.Should().Be(JsonValueKind.Null);
        query.Should().NotContain(["suppliers", "supplier"]);
        mutation.Should().NotContain(["createSupplier", "updateSupplier", "deleteSupplier"]);
        product.Should().Contain("category").And.NotContain("replacedBy");
        filter.Should().Contain("category").And.NotContain("replacedBy");
        sort.Should().NotContain("replacedBy");
    }

    [Fact]
    public async Task Nested_only_has_no_root_fields_or_mutations()
    {
        await using var host = await StartAsync();

        var query = await FieldNamesAsync(host, "Query");
        var mutation = await FieldNamesAsync(host, "Mutation");
        var root = await host.Client().QueryAsync("{ stockLevels { nodes { warehouse } } }", cancellationToken: Ct);
        var create = await host.Client().QueryAsync(
            """mutation { createStockLevel(input: { productId: 1, warehouse: "East", quantity: 1 }) { warehouse } }""",
            cancellationToken: Ct);

        query.Should().Contain(["products", "product"]).And.NotContain(["stockLevels", "stockLevel"]);
        mutation.Should().Contain("createProduct").And.NotContain(["createStockLevel", "updateStockLevel", "deleteStockLevel"]);
        (await TypeAsync(host, "StockLevel")).ValueKind.Should().NotBe(JsonValueKind.Null);
        (await TypeAsync(host, "CreateStockLevelInput")).ValueKind.Should().Be(JsonValueKind.Null);
        (await TypeAsync(host, "UpdateStockLevelPayload")).ValueKind.Should().Be(JsonValueKind.Null);
        (await TypeAsync(host, "DeleteStockLevelInput")).ValueKind.Should().Be(JsonValueKind.Null);
        root.ErrorList.Should().ContainSingle().Which.GetProperty("message").GetString().Should().Contain("stockLevels");
        create.ErrorList.Should().ContainSingle().Which.GetProperty("message").GetString().Should().Contain("createStockLevel");
    }

    [Fact]
    public async Task Nested_only_is_selectable_through_navigation()
    {
        await using var host = await StartAsync();

        var response = await host.Client().QueryAsync(
            """
            {
              product(id: 1) { stockLevels { warehouse quantity product { name } } }
              filtered: products(where: { stockLevels: { some: { quantity: { gt: 4 } } } }) { nodes { name } }
            }
            """,
            cancellationToken: Ct);

        response.ErrorList.Should().BeEmpty();
        var levels = response.Data.GetProperty("product").GetProperty("stockLevels").EnumerateArray().ToList();
        levels.Select(l => l.GetProperty("warehouse").GetString()).Should().BeEquivalentTo("North", "South");
        levels.Select(l => l.GetProperty("product").GetProperty("name").GetString()).Should().AllBe("Hammer");
        response.Data.GetProperty("filtered").GetProperty("nodes").EnumerateArray()
            .Select(p => p.GetProperty("name").GetString()).Should().Equal("Hammer");
    }

    [Fact]
    public async Task Where_across_hidden_navigation_is_refused()
    {
        await using var host = await StartAsync();

        var response = await host.Client().QueryAsync(
            """{ products(where: { replacedBy: { name: { eq: "Hammer" } } }) { nodes { name } } }""",
            cancellationToken: Ct);
        var selected = await host.Client().QueryAsync("{ products { nodes { name replacedBy { name } } } }", cancellationToken: Ct);

        response.Data.ValueKind.Should().NotBe(JsonValueKind.Object);
        response.ErrorList.Should().ContainSingle().Which.GetProperty("message").GetString().Should().Contain("replacedBy");
        selected.ErrorList.Should().ContainSingle().Which.GetProperty("message").GetString().Should().Contain("replacedBy");
        host.Commands.Should().BeEmpty();
    }

    [Fact]
    public async Task Operation_bound_to_nested_only_is_left_out_with_a_warning()
    {
        await using var host = await StartAsync();

        var query = await FieldNamesAsync(host, "Query");

        query.Should().NotContain(["stockNoteStockLevel", "stockTotalStockLevels", "stockTotal"]);
        var warnings = Warnings(host);
        warnings.Should().Contain("GraphQL schema: Operation StockNote is bound to StockLevel, which is reachable only through navigations; it is left out.");
        warnings.Should().Contain("GraphQL schema: Operation StockTotal is bound to StockLevel, which is reachable only through navigations; it is left out.");
    }

    [Fact]
    public async Task No_warning_for_configured_omissions()
    {
        await using var host = await StartAsync();

        await FieldNamesAsync(host, "Query");

        var warnings = Warnings(host);
        warnings.Should().NotContain(m => m.Contains("Supplier", StringComparison.Ordinal));
        warnings.Should().NotContain(m => m.Contains("ReplacedBy", StringComparison.Ordinal));
        warnings.Where(m => m.Contains("StockLevel", StringComparison.Ordinal))
            .Should().OnlyContain(m => m.Contains("reachable only through navigations", StringComparison.Ordinal));
    }

    private static Task<GraphQLTestHost> StartAsync()
        => GraphQLTestHost.StartAsync(
            model: m => m
                .BoundFunction<StockNote, StockLevel, NoArgs, string>("StockNote")
                .CollectionFunction<StockTotal, StockLevel, NoArgs, int>("StockTotal")
                .Configure(static r => new ApiConfiguration<ShopContext>(r)
                    .Hide(db => db.Suppliers)
                    .NestedOnly(db => db.StockLevels)
                    .Hide<Product>(p => p.ReplacedBy)),
            operations:
            [
                new OperationEntry<NoArgs>("StockNote", typeof(StockNote), typeof(StockLevel), [], [], false, _ => NoArgs.Value),
                new OperationEntry<NoArgs>("StockTotal", typeof(StockTotal), typeof(StockLevel), [], [], false, _ => NoArgs.Value),
            ],
            services: s => s.AddScoped<StockNote>().AddScoped<StockTotal>());

    private static List<string> Warnings(GraphQLTestHost host)
        => host.Logs.Entries
            .Where(e => e.Level == LogLevel.Warning && e.Message.StartsWith("GraphQL schema:", StringComparison.Ordinal))
            .Select(e => e.Message)
            .ToList();

    private static async Task<JsonElement> TypeAsync(GraphQLTestHost host, string type)
    {
        var response = await host.Client().QueryAsync(
            $$"""{ __type(name: "{{type}}") { kind fields { name type { {{TypeRef}} } } inputFields { name } } }""",
            cancellationToken: Ct);
        response.ErrorList.Should().BeEmpty();
        return response.Data.GetProperty("__type");
    }

    private static async Task<List<string>> FieldNamesAsync(GraphQLTestHost host, string type)
        => [.. (await TypeAsync(host, type)).GetProperty("fields").EnumerateArray().Select(f => f.GetProperty("name").GetString()!)];

    private static async Task<List<string>> InputFieldNamesAsync(GraphQLTestHost host, string type)
        => [.. (await TypeAsync(host, type)).GetProperty("inputFields").EnumerateArray().Select(f => f.GetProperty("name").GetString()!)];
}
