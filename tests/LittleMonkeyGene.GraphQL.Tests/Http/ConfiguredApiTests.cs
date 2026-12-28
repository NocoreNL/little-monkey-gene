using System.Text.Json;
using LittleMonkeyGene.Samples.Shop;
using LittleMonkeyGene.Testing.Hosting;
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
/// An action bound to a stock level, which the configuration makes nested-only.
/// </summary>
public sealed class Recount : IBoundAction<StockLevel, NoArgs, NoResult>
{
    public ValueTask<ApiResult<NoResult>> InvokeAsync(StockLevel entity, NoArgs args, ActionContext context, CancellationToken cancellationToken)
        => ValueTask.FromResult<ApiResult<NoResult>>(NoResult.Value);
}

/// <summary>
/// The stock levels of four and more as a list, the largest first: an unbound function over the nested-only stock
/// levels, which an operation may read at the root.
/// </summary>
public sealed class TopStock : IFunction<NoArgs, IReadOnlyList<StockLevel>>
{
    public IReadOnlyList<StockLevel> Invoke(NoArgs args, FunctionContext context)
        => [.. context.Query.Set<StockLevel>().Where(s => s.Quantity >= 4).OrderByDescending(s => s.Quantity)];
}

/// <summary>
/// The stock levels below four: an unbound composable function over the nested-only stock levels, which an operation
/// may read at the root.
/// </summary>
public sealed class LowStock : IFunction<NoArgs, IQueryable<StockLevel>>
{
    public IQueryable<StockLevel> Invoke(NoArgs args, FunctionContext context) => context.Query.Set<StockLevel>().Where(s => s.Quantity < 4);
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
        var mutation = await FieldNamesAsync(host, "Mutation");

        query.Should().NotContain(["stockNoteStockLevel", "stockTotalStockLevels", "stockTotal"]);
        mutation.Should().Contain("discontinueProduct").And.NotContain(["recountStockLevel", "recount"]);
        (await TypeAsync(host, "RecountStockLevelInput")).ValueKind.Should().Be(JsonValueKind.Null);
        var warnings = Warnings(host);
        warnings.Should().Contain("GraphQL schema of ShopContext: Operation Recount is bound to StockLevel, which is reachable only through navigations; it is left out.");
        warnings.Should().Contain("GraphQL schema of ShopContext: Operation StockNote is bound to StockLevel, which is reachable only through navigations; it is left out.");
        warnings.Should().Contain("GraphQL schema of ShopContext: Operation StockTotal is bound to StockLevel, which is reachable only through navigations; it is left out.");
    }

    [Fact]
    public async Task Function_returning_nested_only_type_is_served_through_its_connection()
    {
        await using var host = await StartAsync();

        var field = (await TypeAsync(host, "Query")).GetProperty("fields").EnumerateArray()
            .Single(f => f.GetProperty("name").GetString() == "lowStock");
        var response = await host.Client().QueryAsync(
            "{ lowStock(order: [{ quantity: ASC }]) { totalCount nodes { warehouse quantity product { name } } } }",
            cancellationToken: Ct);

        field.GetProperty("type").GetProperty("name").GetString().Should().Be("StockLevelsConnection");
        response.ErrorList.Should().BeEmpty();
        var low = response.Data.GetProperty("lowStock");
        low.GetProperty("totalCount").GetInt32().Should().Be(3);
        low.GetProperty("nodes").EnumerateArray().Select(n => n.GetProperty("quantity").GetInt32()).Should().Equal(0, 2, 3);
        low.GetProperty("nodes")[0].GetProperty("product").GetProperty("name").GetString().Should().Be("Hammer");
    }

    [Fact]
    public async Task Function_returning_a_list_of_nested_only_type_is_read_again_for_its_navigations()
    {
        // The list is read again by key to load the product: the nested-only set is addressed for that read, and the
        // filters of the products still apply: the lantern is another tenant's, the rake is retired. A hidden navigation
        // stays refused.
        await using var host = await StartAsync();

        var response = await host.Client().QueryAsync(
            "{ topStock { warehouse quantity product { name } } }",
            cancellationToken: Ct);
        var hidden = await host.Client().QueryAsync(
            "{ topStock { warehouse product { replacedBy { name } } } }",
            cancellationToken: Ct);

        response.ErrorList.Should().BeEmpty();
        var top = response.Data.GetProperty("topStock").EnumerateArray().ToList();
        top.Select(s => s.GetProperty("quantity").GetInt32()).Should().Equal(8, 5, 4);
        top.Select(s => s.GetProperty("product").ValueKind == JsonValueKind.Null ? null : s.GetProperty("product").GetProperty("name").GetString())
            .Should().Equal(null, "Hammer", null);
        hidden.ErrorList.Should().ContainSingle().Which.GetProperty("message").GetString().Should().Contain("replacedBy");
    }

    [Fact]
    public async Task Schema_without_query_fields_stops_startup()
    {
        var start = () => LedgerHost.StartAsync(model: m => m.Configure(static r => new ApiConfiguration<Models.LedgerContext>(r)
            .Hide(db => db.Memos)
            .Hide(db => db.LineItems)
            .NestedOnly(db => db.Accounts)
            .NestedOnly(db => db.SavingsAccounts)
            .NestedOnly(db => db.Postings)
            .NestedOnly(db => db.Branches)));

        (await start.Should().ThrowAsync<InvalidOperationException>()).WithMessage(
            "The GraphQL schema of LedgerContext has no Query fields: no entity set is exposed at the top level and there are no functions.");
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
                .BoundAction<Recount, StockLevel, NoArgs, NoResult>("Recount")
                .Function<LowStock, NoArgs, IQueryable<StockLevel>>("LowStock")
                .Function<TopStock, NoArgs, IReadOnlyList<StockLevel>>("TopStock")
                .Configure(static r => new ApiConfiguration<ShopContext>(r)
                    .Hide(db => db.Suppliers)
                    .NestedOnly(db => db.StockLevels)
                    .Hide<Product>(p => p.ReplacedBy)),
            operations:
            [
                new OperationEntry<NoArgs>("StockNote", typeof(StockNote), typeof(StockLevel), [], [], false, _ => NoArgs.Value),
                new OperationEntry<NoArgs>("StockTotal", typeof(StockTotal), typeof(StockLevel), [], [], false, _ => NoArgs.Value),
                new OperationEntry<NoArgs>("Recount", typeof(Recount), typeof(StockLevel), [], [], false, _ => NoArgs.Value),
                new OperationEntry<NoArgs>("LowStock", typeof(LowStock), null, [], [], false, _ => NoArgs.Value),
                new OperationEntry<NoArgs>("TopStock", typeof(TopStock), null, [], [], false, _ => NoArgs.Value),
            ],
            services: s => s.AddScoped<StockNote>().AddScoped<StockTotal>().AddScoped<Recount>().AddScoped<LowStock>().AddScoped<TopStock>());

    private static List<string> Warnings(GraphQLTestHost host)
        => host.Logs.Entries
            .Where(e => e.Level == LogLevel.Warning && e.Message.StartsWith("GraphQL schema of ShopContext:", StringComparison.Ordinal))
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
