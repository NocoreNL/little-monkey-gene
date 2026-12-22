using System.Text.Json;
using LittleMonkeyGene.Testing.Hosting;

namespace LittleMonkeyGene.GraphQL.Tests.Http;

/// <summary>
/// The <c>where</c> argument over HTTP, on the sample's data: tenant 1 sees the hammer and the saw; tenant 2 the drill
/// (tools) and the lantern (in the hidden archive category); the rake is tenant 1's but retired. The saw's replacement
/// is the drill, hidden from tenant 1; the lantern's is the drill too, visible to tenant 2.
/// </summary>
public sealed class WhereTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData("1")]
    [InlineData("2")] // the lantern is tenant 2's, in the archive: only the guard inside the predicate keeps it out
    public async Task Where_through_a_reference_cannot_match_a_hidden_category(string tenant)
    {
        await using var shop = await ShopFactory.StartAsync();

        var response = await shop.Client(tenant: tenant).QueryAsync(
            """{ products(where: { category: { name: { eq: "Archive" } } }) { nodes { name } } }""",
            cancellationToken: Ct);

        response.ErrorList.Should().BeEmpty();
        Names(response, "products").Should().BeEmpty();
    }

    [Fact]
    public async Task Where_through_a_reference_matches_a_visible_category()
    {
        await using var shop = await ShopFactory.StartAsync();

        var response = await shop.Client(tenant: "2").QueryAsync(
            """{ products(where: { category: { name: { eq: "Tools" } } }) { nodes { name } } }""",
            cancellationToken: Ct);

        response.ErrorList.Should().BeEmpty();
        Names(response, "products").Should().Equal("Drill");
    }

    [Theory]
    [InlineData("1", new string[0])] // only tenant 2 has a drill
    [InlineData("2", new[] { "Tools" })]
    public async Task Some_over_a_collection_cannot_match_another_tenants_product(string tenant, string[] expected)
    {
        await using var shop = await ShopFactory.StartAsync();

        var response = await shop.Client(tenant: tenant).QueryAsync(
            """{ categories(where: { products: { some: { name: { eq: "Drill" } } } }) { nodes { name } } }""",
            cancellationToken: Ct);

        response.ErrorList.Should().BeEmpty();
        Names(response, "categories").Should().Equal(expected);
    }

    [Theory]
    [InlineData("""{ products: { all: { price: { gte: 10 } } } }""", new[] { "Tools", "Garden" })] // the garden's only product is the retired rake
    [InlineData("""{ products: { none: { discontinued: { eq: true } } } }""", new[] { "Garden" })]
    [InlineData("""{ products: { some: {} } }""", new[] { "Tools" })]
    public async Task All_and_none_see_only_visible_products(string where, string[] expected)
    {
        await using var shop = await ShopFactory.StartAsync();

        var response = await shop.Client(tenant: "1").QueryAsync(
            $$"""{ categories(where: {{where}}) { nodes { name } } }""",
            cancellationToken: Ct);

        response.ErrorList.Should().BeEmpty();
        Names(response, "categories").Should().Equal(expected);
    }

    [Theory]
    [InlineData("""{ name: { startsWith: "Ha" } }""", new[] { "Hammer" })]
    [InlineData("""{ name: { contains: "a" }, price: { gt: 15 } }""", new[] { "Saw" })]
    [InlineData("""{ name: { gte: "I" } }""", new[] { "Saw" })]
    [InlineData("""{ or: [{ id: { eq: 1 } }, { discontinued: { eq: true } }] }""", new[] { "Hammer", "Saw" })]
    [InlineData("""{ status: { eq: ACTIVE } }""", new[] { "Hammer", "Saw" })]
    [InlineData("""{ status: { eq: RETIRED } }""", new string[0])] // Review Focus 3: the rake is retired, so hidden
    [InlineData("""{ replacedById: { eq: null } }""", new[] { "Hammer" })]
    public async Task Scalar_operations_filter_the_list(string where, string[] expected)
    {
        await using var shop = await ShopFactory.StartAsync();

        var response = await shop.Client(tenant: "1").QueryAsync(
            $$"""{ products(where: {{where}}) { nodes { name } } }""",
            cancellationToken: Ct);

        response.ErrorList.Should().BeEmpty();
        Names(response, "products").Should().Equal(expected);
    }

    [Theory]
    [InlineData("1", "eq", new[] { "Hammer", "Saw" })] // the hammer's is missing, the saw's (the drill) hidden: both read as null
    [InlineData("1", "neq", new string[0])]
    [InlineData("2", "eq", new[] { "Drill" })]
    [InlineData("2", "neq", new[] { "Lantern" })]
    public async Task Reference_compared_with_null_reads_a_hidden_reference_as_null(string tenant, string operation, string[] expected)
    {
        await using var shop = await ShopFactory.StartAsync();

        var response = await shop.Client(tenant: tenant).QueryAsync(
            $$"""{ products(where: { replacedBy: { {{operation}}: null } }) { nodes { name } } }""",
            cancellationToken: Ct);

        response.ErrorList.Should().BeEmpty();
        Names(response, "products").Should().Equal(expected);
    }

    [Theory]
    [InlineData("""{ id: { eq: null } }""", "*'id' of Product cannot be null*")] // Review Focus 3
    [InlineData("""{ name: { eq: null } }""", "*'name' of Product cannot be null*")]
    [InlineData("""{ price: { gt: null } }""", "*'gt' on property 'price'*cannot take null*")]
    public async Task Null_without_a_meaning_is_INVALID_ARGUMENT_and_leaves_a_sibling_field_intact(string where, string message)
    {
        await using var shop = await ShopFactory.StartAsync();

        var response = await shop.Client(tenant: "1").QueryAsync(
            $$"""{ products(where: {{where}}) { nodes { name } } categories { nodes { name } } }""",
            cancellationToken: Ct);

        response.ErrorCodes.Should().Equal("INVALID_ARGUMENT");
        response.ErrorList[0].GetProperty("message").GetString().Should().Match(message);
        response.ErrorList[0].GetProperty("path").EnumerateArray().Select(p => p.GetString()).Should().Equal("products");
        response.Data.GetProperty("products").ValueKind.Should().Be(JsonValueKind.Null);
        Names(response, "categories").Should().Equal("Tools", "Garden");
    }

    [Fact]
    public async Task Value_of_the_wrong_kind_is_refused_by_validation()
    {
        await using var shop = await ShopFactory.StartAsync();

        var response = await shop.Client(tenant: "1").QueryAsync(
            """{ products(where: { price: { eq: "x" } }) { nodes { name } } }""",
            cancellationToken: Ct);

        response.ErrorList.Should().NotBeEmpty();
        response.Data.ValueKind.Should().NotBe(JsonValueKind.Object, "a document that fails validation does not run");
    }

    [Fact]
    public async Task Where_over_a_limit_is_INVALID_ARGUMENT()
    {
        await using var host = await GraphQLTestHost.StartAsync(options: o => o.MaxFilterNavigations = 1);

        var response = await host.Client().QueryAsync(
            """{ products(where: { category: { products: { some: { id: { eq: 1 } } } } }) { nodes { name } } }""",
            cancellationToken: Ct);

        response.ErrorCodes.Should().Equal("INVALID_ARGUMENT");
        response.ErrorList[0].GetProperty("message").GetString().Should().Contain("more than 1 navigations");
        host.Commands.Should().BeEmpty("the argument is refused before any query runs");
    }

    [Fact]
    public async Task Values_reach_the_database_as_parameters()
    {
        await using var host = await GraphQLTestHost.StartAsync();

        var response = await host.Client().QueryAsync(
            """{ products(where: { name: { startsWith: "Hamm" }, price: { gt: 9.25 }, category: { name: { neq: "Gardening" } } }) { nodes { name } } }""",
            cancellationToken: Ct);

        response.ErrorList.Should().BeEmpty();
        Names(response, "products").Should().Equal("Hammer");
        var command = host.Commands.Should().ContainSingle().Subject;
        command.Should().Contain("@").And.NotContain("Hamm").And.NotContain("9.25").And.NotContain("Gardening");
    }

    [Fact]
    public async Task Variables_are_substituted_in_objects_lists_and_enums()
    {
        await using var shop = await ShopFactory.StartAsync();
        var client = shop.Client(tenant: "1");

        var whole = await client.QueryAsync(
            "query ($w: ProductFilterInput) { products(where: $w) { nodes { name } } }",
            new { w = new { status = new { eq = "ACTIVE" }, name = new { startsWith = "S" } } },
            Ct);
        var nested = await client.QueryAsync(
            "query ($n: String) { products(where: { name: { eq: $n } }) { nodes { name } } }",
            new { n = "Hammer" },
            Ct);
        var list = await client.QueryAsync(
            "query ($or: [ProductFilterInput!]) { products(where: { or: $or }) { nodes { name } } }",
            new { or = new object[] { new { id = new { eq = 1 } }, new { id = new { eq = 2 } } } },
            Ct);
        var none = await client.QueryAsync(
            "query ($w: ProductFilterInput) { products(where: $w) { nodes { name } } }",
            new { w = (object?)null },
            Ct);

        whole.ErrorList.Should().BeEmpty();
        Names(whole, "products").Should().Equal("Saw");
        nested.ErrorList.Should().BeEmpty();
        Names(nested, "products").Should().Equal("Hammer");
        list.ErrorList.Should().BeEmpty();
        Names(list, "products").Should().Equal("Hammer", "Saw");
        none.ErrorList.Should().BeEmpty();
        Names(none, "products").Should().Equal("Hammer", "Saw");
    }

    [Fact]
    public async Task Filter_input_types_are_in_the_schema()
    {
        await using var shop = await ShopFactory.StartAsync();

        var response = await shop.Client().QueryAsync(
            """
            {
              product: __type(name: "ProductFilterInput") { inputFields { name type { name } } }
              reference: __type(name: "CategoryReferenceFilterInput") { inputFields { name } }
              list: __type(name: "ProductListFilterInput") { inputFields { name } }
              string: __type(name: "StringOperationFilterInput") { inputFields { name } }
              boolean: __type(name: "BooleanOperationFilterInput") { inputFields { name } }
              status: __type(name: "ProductStatusOperationFilterInput") { inputFields { name type { name } } }
              products: __type(name: "Query") { fields { name args { name type { name } } } }
            }
            """,
            cancellationToken: Ct);

        response.ErrorList.Should().BeEmpty();
        var product = Fields(response.Data.GetProperty("product"));
        product.Should().StartWith(["and", "or"]).And.Contain(["id", "name", "status", "category", "replacedBy", "stockLevels"]);
        Type(response.Data.GetProperty("product"), "category").Should().Be("CategoryReferenceFilterInput");
        Type(response.Data.GetProperty("product"), "stockLevels").Should().Be("StockLevelListFilterInput");
        Type(response.Data.GetProperty("product"), "price").Should().Be("FloatOperationFilterInput");
        Fields(response.Data.GetProperty("reference")).Should().Contain(["eq", "neq", "and", "or", "id", "name", "products"]);
        Fields(response.Data.GetProperty("list")).Should().Equal("some", "all", "none");
        Fields(response.Data.GetProperty("string")).Should().Equal("eq", "neq", "gt", "gte", "lt", "lte", "contains", "startsWith", "endsWith");
        Fields(response.Data.GetProperty("boolean")).Should().Equal("eq", "neq");
        Type(response.Data.GetProperty("status"), "eq").Should().Be("ProductStatus");
        var products = response.Data.GetProperty("products").GetProperty("fields").EnumerateArray()
            .Single(f => f.GetProperty("name").GetString() == "products");
        products.GetProperty("args").EnumerateArray().Select(a => (a.GetProperty("name").GetString(), a.GetProperty("type").GetProperty("name").GetString()))
            .Should().Contain(("where", "ProductFilterInput"));
    }

    private static IReadOnlyList<string?> Names(GraphQLResponse response, string field)
        => [.. ReadTests.Nodes(response.Data, field).Select(n => n.GetProperty("name").GetString())];

    private static IReadOnlyList<string?> Fields(JsonElement type)
        => [.. type.GetProperty("inputFields").EnumerateArray().Select(f => f.GetProperty("name").GetString())];

    private static string? Type(JsonElement type, string field)
        => type.GetProperty("inputFields").EnumerateArray().Single(f => f.GetProperty("name").GetString() == field)
            .GetProperty("type").GetProperty("name").GetString();
}
