using System.Text.Json;
using LittleMonkeyGene.Samples.Shop;
using LittleMonkeyGene.Testing;
using LittleMonkeyGene.Testing.Hosting;

namespace LittleMonkeyGene.GraphQL.Tests.Http;

/// <summary>
/// Pages through tenant 1's 250 products (the sample's smoke seed) with <c>order</c>, <c>first</c> and <c>after</c>,
/// and counts them with <c>totalCount</c>.
/// </summary>
public sealed class PagingTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData("")]
    [InlineData("order: [{ price: DESC }]")]
    [InlineData("order: { name: ASC }")]
    [InlineData("order: [{ price: ASC }, { name: DESC }]")]
    public async Task Pages_of_100_reach_the_end_in_three_pages_without_duplicates_or_gaps(string order)
    {
        await using var shop = await ShopFactory.StartAsync(bulkProducts: ShopSeed.SmokeBulkProducts);
        var client = shop.Client(tenant: "1");
        var all = await client.QueryAsync($"{{ products(first: 100 {order}) {{ nodes {{ id }} }} }}", cancellationToken: Ct);
        all.ErrorList.Should().BeEmpty();

        var ids = new List<int>();
        var sizes = new List<int>();
        string? after = null;
        var hasNextPage = true;
        while (hasNextPage)
        {
            sizes.Count.Should().BeLessThan(4, "three pages hold 250 products");
            var argument = after is null ? string.Empty : $"after: \"{after}\"";
            var page = await client.QueryAsync(
                $"{{ products(first: 100 {order} {argument}) {{ edges {{ cursor node {{ id }} }} pageInfo {{ hasNextPage hasPreviousPage startCursor endCursor }} }} }}",
                cancellationToken: Ct);
            page.ErrorList.Should().BeEmpty();
            var products = page.Data.GetProperty("products");
            var edges = products.GetProperty("edges").EnumerateArray().ToList();
            var pageInfo = products.GetProperty("pageInfo");
            ids.AddRange(edges.Select(e => e.GetProperty("node").GetProperty("id").GetInt32()));
            sizes.Add(edges.Count);
            pageInfo.GetProperty("hasPreviousPage").GetBoolean().Should().BeFalse();
            pageInfo.GetProperty("startCursor").GetString().Should().Be(edges[0].GetProperty("cursor").GetString());
            after = pageInfo.GetProperty("endCursor").GetString();
            after.Should().Be(edges[^1].GetProperty("cursor").GetString());
            hasNextPage = pageInfo.GetProperty("hasNextPage").GetBoolean();
        }

        sizes.Should().Equal(100, 100, 50);
        ids.Should().OnlyHaveUniqueItems().And.HaveCount(250);

        // The first page is what the same ordering gives without a cursor.
        ids.Take(100).Should().Equal(all.Data.GetProperty("products").GetProperty("nodes").EnumerateArray().Select(n => n.GetProperty("id").GetInt32()));
    }

    [Fact]
    public async Task Price_descending_pages_follow_price_then_key()
    {
        await using var shop = await ShopFactory.StartAsync(bulkProducts: ShopSeed.SmokeBulkProducts);
        var client = shop.Client(tenant: "1");

        var rows = new List<(int Id, double Price)>();
        string? after = null;
        do
        {
            var argument = after is null ? string.Empty : $"after: \"{after}\"";
            var page = await client.QueryAsync(
                $"{{ products(first: 100 order: [{{ price: DESC }}] {argument}) {{ nodes {{ id price }} pageInfo {{ hasNextPage endCursor }} }} }}",
                cancellationToken: Ct);
            page.ErrorList.Should().BeEmpty();
            var products = page.Data.GetProperty("products");
            rows.AddRange(products.GetProperty("nodes").EnumerateArray().Select(n => (n.GetProperty("id").GetInt32(), n.GetProperty("price").GetDouble())));
            after = products.GetProperty("pageInfo").GetProperty("hasNextPage").GetBoolean()
                ? products.GetProperty("pageInfo").GetProperty("endCursor").GetString()
                : null;
        }
        while (after is not null);

        rows.Should().HaveCount(250);
        rows.Should().Equal(rows.OrderByDescending(r => r.Price).ThenBy(r => r.Id));
        rows.Take(3).Select(r => r.Id).Should().Equal(2, 1, 301);
    }

    [Fact]
    public async Task Ordering_column_not_selected_still_gives_a_cursor_that_pages()
    {
        await using var shop = await ShopFactory.StartAsync(bulkProducts: 10);
        var client = shop.Client(tenant: "1");

        var first = await client.QueryAsync(
            "{ products(first: 2 order: { name: DESC }) { nodes { id } pageInfo { endCursor } } }", cancellationToken: Ct);
        var after = first.Data.GetProperty("products").GetProperty("pageInfo").GetProperty("endCursor").GetString();
        var second = await client.QueryAsync(
            $"{{ products(first: 2 order: {{ name: DESC }} after: \"{after}\") {{ nodes {{ name }} }} }}", cancellationToken: Ct);

        first.ErrorList.Should().BeEmpty();
        second.ErrorList.Should().BeEmpty();

        // Saw, Hammer, Bulk010, Bulk009, ...
        Ids(first.Data).Should().Equal(2, 1);
        second.Data.GetProperty("products").GetProperty("nodes").EnumerateArray().Select(n => n.GetProperty("name").GetString())
            .Should().Equal("Bulk010", "Bulk009");
    }

    [Fact]
    public async Task First_0_is_an_empty_page_that_knows_whether_rows_exist()
    {
        await using var shop = await ShopFactory.StartAsync(bulkProducts: ShopSeed.SmokeBulkProducts);

        var response = await shop.Client(tenant: "1").QueryAsync(
            """
            { some: products(first: 0) { nodes { id } pageInfo { hasNextPage startCursor endCursor } }
              none: products(first: 0, where: { name: { eq: "Nothing" } }) { nodes { id } pageInfo { hasNextPage endCursor } } }
            """,
            cancellationToken: Ct);

        response.ErrorList.Should().BeEmpty();
        var some = response.Data.GetProperty("some");
        some.GetProperty("nodes").GetArrayLength().Should().Be(0);
        some.GetProperty("pageInfo").GetProperty("hasNextPage").GetBoolean().Should().BeTrue();
        some.GetProperty("pageInfo").GetProperty("startCursor").ValueKind.Should().Be(JsonValueKind.Null);
        some.GetProperty("pageInfo").GetProperty("endCursor").ValueKind.Should().Be(JsonValueKind.Null);
        var none = response.Data.GetProperty("none");
        none.GetProperty("nodes").GetArrayLength().Should().Be(0);
        none.GetProperty("pageInfo").GetProperty("hasNextPage").GetBoolean().Should().BeFalse();
    }

    [Fact]
    public async Task First_above_the_page_size_gets_a_full_page()
    {
        await using var shop = await ShopFactory.StartAsync(bulkProducts: ShopSeed.SmokeBulkProducts);

        var response = await shop.Client(tenant: "1").QueryAsync(
            "{ products(first: 500) { nodes { id } pageInfo { hasNextPage } } }", cancellationToken: Ct);

        response.ErrorList.Should().BeEmpty();
        Ids(response.Data).Should().HaveCount(100);
        response.Data.GetProperty("products").GetProperty("pageInfo").GetProperty("hasNextPage").GetBoolean().Should().BeTrue();
    }

    [Fact]
    public async Task Negative_first_is_INVALID_ARGUMENT_and_the_sibling_keeps_its_data()
    {
        await using var shop = await ShopFactory.StartAsync();

        var response = await shop.Client(tenant: "1").QueryAsync(
            "{ products(first: -1) { nodes { id } } categories { nodes { id } } }", cancellationToken: Ct);

        response.ErrorCodes.Should().Equal("INVALID_ARGUMENT");
        response.ErrorList[0].GetProperty("path")[0].GetString().Should().Be("products");
        response.Data.GetProperty("products").ValueKind.Should().Be(JsonValueKind.Null);
        response.Data.GetProperty("categories").GetProperty("nodes").GetArrayLength().Should().BeGreaterThan(0);
    }

    [Theory]
    [InlineData("order: { name: ASC }", "order: { price: ASC }")] // Review Focus 2
    [InlineData("", "order: { price: DESC }")]
    [InlineData("order: { price: DESC }", "order: { price: ASC }")]
    [InlineData("order: { price: DESC }", "")]
    public async Task Cursor_from_another_order_is_INVALID_ARGUMENT(string from, string to)
    {
        await using var shop = await ShopFactory.StartAsync(bulkProducts: 10);
        var client = shop.Client(tenant: "1");
        var first = await client.QueryAsync($"{{ products(first: 2 {from}) {{ pageInfo {{ endCursor }} }} }}", cancellationToken: Ct);
        var cursor = first.Data.GetProperty("products").GetProperty("pageInfo").GetProperty("endCursor").GetString();

        var response = await client.QueryAsync($"{{ products(first: 2 {to} after: \"{cursor}\") {{ nodes {{ id }} }} }}", cancellationToken: Ct);

        response.ErrorCodes.Should().Equal("INVALID_ARGUMENT");
        response.ErrorList[0].GetProperty("message").GetString().Should().Be("The cursor does not belong to this ordering.");
        response.Data.GetProperty("products").ValueKind.Should().Be(JsonValueKind.Null);
    }

    [Theory]
    [InlineData("garbage")]
    [InlineData("")]
    [InlineData("WzFd")]
    public async Task Malformed_cursor_is_INVALID_ARGUMENT(string cursor)
    {
        await using var shop = await ShopFactory.StartAsync();

        var response = await shop.Client(tenant: "1").QueryAsync(
            $"{{ products(after: \"{cursor}\") {{ nodes {{ id }} }} }}", cancellationToken: Ct);

        response.ErrorCodes.Should().Equal("INVALID_ARGUMENT");
        response.ErrorList[0].GetProperty("message").GetString().Should().Be("The cursor does not belong to this ordering.");
    }

    [Fact]
    public async Task Cursor_from_a_products_page_is_refused_by_stock_levels()
    {
        // On the test host: the sample's stock levels are nested-only, so it has no stockLevels root field.
        await using var shop = await GraphQLTestHost.StartAsync();
        var client = shop.Client(tenant: "1");
        var first = await client.QueryAsync("{ products(first: 1) { pageInfo { endCursor } } }", cancellationToken: Ct);
        var cursor = first.Data.GetProperty("products").GetProperty("pageInfo").GetProperty("endCursor").GetString();

        var response = await client.QueryAsync($"{{ stockLevels(after: \"{cursor}\") {{ nodes {{ warehouse }} }} }}", cancellationToken: Ct);

        response.ErrorCodes.Should().Equal("INVALID_ARGUMENT");
    }

    [Fact]
    public async Task Total_count_is_the_filtered_count_beside_a_sibling_root_field()
    {
        // The sample has no context factory: the count, the page and the sibling share one context, one at a time.
        await using var shop = await ShopFactory.StartAsync(bulkProducts: ShopSeed.SmokeBulkProducts);

        var response = await shop.Client(tenant: "1").QueryAsync(
            """
            { all: products(first: 2) { totalCount nodes { id } }
              bulk: products(first: 2, where: { name: { startsWith: "Bulk" } }, order: { name: DESC }) { totalCount nodes { name } }
              after: products(first: 2, where: { price: { gt: 1 } }) { totalCount }
              categories { nodes { name } } }
            """,
            cancellationToken: Ct);

        response.ErrorList.Should().BeEmpty();
        response.Data.GetProperty("all").GetProperty("totalCount").GetInt32().Should().Be(250);
        response.Data.GetProperty("all").GetProperty("nodes").GetArrayLength().Should().Be(2);
        response.Data.GetProperty("bulk").GetProperty("totalCount").GetInt32().Should().Be(200);
        response.Data.GetProperty("bulk").GetProperty("nodes")[0].GetProperty("name").GetString().Should().Be("Bulk200");
        response.Data.GetProperty("after").GetProperty("totalCount").GetInt32().Should().Be(50);
        response.Data.GetProperty("categories").GetProperty("nodes").GetArrayLength().Should().BeGreaterThan(0);
    }

    [Fact]
    public async Task Total_count_ignores_after()
    {
        await using var shop = await ShopFactory.StartAsync(bulkProducts: 10);
        var client = shop.Client(tenant: "1");
        var first = await client.QueryAsync("{ products(first: 5) { pageInfo { endCursor } } }", cancellationToken: Ct);
        var cursor = first.Data.GetProperty("products").GetProperty("pageInfo").GetProperty("endCursor").GetString();

        var response = await client.QueryAsync($"{{ products(first: 5 after: \"{cursor}\") {{ totalCount nodes {{ id }} }} }}", cancellationToken: Ct);

        response.ErrorList.Should().BeEmpty();
        response.Data.GetProperty("products").GetProperty("totalCount").GetInt32().Should().Be(12);
        Ids(response.Data).Should().HaveCount(5);
    }

    [Fact]
    public async Task Total_count_runs_only_when_selected()
    {
        await using var host = await GraphQLTestHost.StartAsync();
        var client = host.Client();

        var without = await client.QueryAsync("{ products { nodes { id } } }", cancellationToken: Ct);
        var withoutCommands = host.Commands.Count;
        var with = await client.QueryAsync("{ products { totalCount nodes { id } } }", cancellationToken: Ct);
        var withCommands = host.Commands.Skip(withoutCommands).ToList();

        without.ErrorList.Should().BeEmpty();
        with.ErrorList.Should().BeEmpty();
        withoutCommands.Should().Be(1);

        // The same counts on every provider; Npgsql writes count(*) in lower case.
        host.Commands.Take(withoutCommands).Should().NotContain(c => c.Contains("COUNT(", StringComparison.OrdinalIgnoreCase));
        withCommands.Should().HaveCount(2).And.ContainSingle(c => c.Contains("COUNT(", StringComparison.OrdinalIgnoreCase));
        with.Data.GetProperty("products").GetProperty("totalCount").GetInt32().Should().Be(2);
    }

    [Theory]
    [InlineData("ASC")]
    [InlineData("DESC")]
    public async Task Nullable_column_is_ordered_by_its_null_rank_first(string direction)
    {
        await using var host = await GraphQLTestHost.StartAsync();
        var client = host.Client();

        var nullable = await client.QueryAsync($"{{ products(order: {{ replacedById: {direction} }}) {{ nodes {{ id }} }} }}", cancellationToken: Ct);
        var nullableSql = host.Commands[^1];
        var required = await client.QueryAsync($"{{ products(order: {{ name: {direction} }}) {{ nodes {{ id }} }} }}", cancellationToken: Ct);
        var requiredSql = host.Commands[^1];

        nullable.ErrorList.Should().BeEmpty();
        required.ErrorList.Should().BeEmpty();

        // The rank puts null first ascending and last descending on every provider, not only SQLite.
        // Identifiers are written as the provider quotes them (brackets on SQL Server, a bare alias on PostgreSQL).
        var suffix = direction == "DESC" ? " DESC" : string.Empty;
        var column = SqlPatterns.IdentifierPattern("p") + @"\." + SqlPatterns.IdentifierPattern("ReplacedById");
        var key = SqlPatterns.IdentifierPattern("p") + @"\." + SqlPatterns.IdentifierPattern("Id");
        var orderBy = nullableSql[nullableSql.IndexOf("ORDER BY", StringComparison.Ordinal)..];
        orderBy.Should().MatchRegex(
            $@"^ORDER BY CASE\s+WHEN {column} IS NULL THEN 0\s+ELSE 1\s+END{suffix}, {column}{suffix}, {key}");
        requiredSql.Should().NotContain("CASE", "a column that cannot be null needs no rank");
    }

    [Fact]
    public async Task Order_through_a_navigation_is_refused_by_validation()
    {
        await using var shop = await ShopFactory.StartAsync();

        var response = await shop.Client(tenant: "1").QueryAsync(
            "{ products(order: { category: { name: ASC } }) { nodes { id } } }", cancellationToken: Ct);

        response.ErrorList.Should().NotBeEmpty();
        response.ErrorList[0].GetProperty("message").GetString().Should().Contain("category");
        response.Data.ValueKind.Should().Be(JsonValueKind.Undefined, "a request that fails validation does not run");
    }

    [Fact]
    public async Task Sort_input_has_the_root_scalars_with_an_order()
    {
        await using var shop = await ShopFactory.StartAsync();

        var response = await shop.Client(tenant: "1").QueryAsync(
            """{ __type(name: "ProductSortInput") { inputFields { name type { name } } } }""", cancellationToken: Ct);

        response.ErrorList.Should().BeEmpty();
        var fields = response.Data.GetProperty("__type").GetProperty("inputFields").EnumerateArray()
            .Select(f => (f.GetProperty("name").GetString(), f.GetProperty("type").GetProperty("name").GetString())).ToList();
        fields.Should().Contain(("price", "SortEnumType")).And.Contain(("name", "SortEnumType")).And.Contain(("status", "SortEnumType"));
        fields.Select(f => f.Item1).Should().NotContain(["category", "stockLevels", "discontinued"]);
    }

    private static IEnumerable<int> Ids(JsonElement data)
        => data.GetProperty("products").GetProperty("nodes").EnumerateArray().Select(n => n.GetProperty("id").GetInt32());
}
