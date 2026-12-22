using System.Net;
using System.Text.Json;
using LittleMonkeyGene.Testing.Hosting;

namespace LittleMonkeyGene.OData.Tests.Http;

public sealed class PagingTests
{
    private const int TenantOneProducts = 250;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task First_page_has_next_link()
    {
        await using var shop = await ShopFactory.StartAsync(bulkProducts: 248);

        using var page = await GetAsync(shop.Client(), "/odata/Products");

        Items(page).Should().HaveCount(100);
        NextLink(page).Should().NotBeNull();
        Query(NextLink(page)!).Should().Contain("$skip=100");
    }

    [Fact]
    public async Task Following_next_links_reaches_the_end_without_an_empty_page()
    {
        await using var shop = await ShopFactory.StartAsync(bulkProducts: 248);
        var client = shop.Client();

        var sizes = new List<int>();
        var names = new List<string?>();
        var url = "/odata/Products";
        while (url is not null)
        {
            using var page = await GetAsync(client, url);
            sizes.Add(Items(page).Count);
            names.AddRange(Items(page).Select(e => e.GetProperty("Name").GetString()));
            url = NextLink(page);
        }

        sizes.Should().Equal(100, 100, 50);
        names.Should().OnlyHaveUniqueItems().And.HaveCount(TenantOneProducts);
    }

    [Fact]
    public async Task Exactly_full_last_page_has_no_next_link()
    {
        await using var shop = await ShopFactory.StartAsync(bulkProducts: 248);
        var client = shop.Client();
        var filter = "/odata/Products?$filter=" + Uri.EscapeDataString("Price lt 1.5");

        using var first = await GetAsync(client, filter);
        using var second = await GetAsync(client, NextLink(first)!);

        Items(first).Should().HaveCount(100);
        Items(second).Should().HaveCount(100);
        NextLink(second).Should().BeNull();
    }

    [Fact]
    public async Task Next_link_keeps_query_options()
    {
        await using var shop = await ShopFactory.StartAsync(bulkProducts: 248);

        using var page = await GetAsync(shop.Client(), "/odata/Products?$filter=Price gt 0&$orderby=Name&$select=Name&$count=true");

        var query = Query(NextLink(page)!);
        query.Should().Contain("$filter=Price%20gt%200").And.Contain("$orderby=Name").And.Contain("$select=Name").And.Contain("$count=true").And.Contain("$skip=100");
    }

    [Fact]
    public async Task Next_link_is_absolute_and_encodes_quotes_and_spaces()
    {
        await using var shop = await ShopFactory.StartAsync(bulkProducts: 248);
        var client = shop.Client();
        var filter = "Name ne 'O''Brien' and Price gt 0";

        using var page = await GetAsync(client, "/odata/Products?$filter=" + Uri.EscapeDataString(filter));

        var link = new Uri(NextLink(page)!, UriKind.Absolute);
        link.AbsolutePath.Should().Be("/odata/Products");
        link.Query.Should().Contain("%27O%27%27Brien%27").And.NotContain(" ");
        using var next = await GetAsync(client, link.ToString());
        Items(next).Should().HaveCount(100);
    }

    [Fact]
    public async Task Next_link_keeps_options_named_in_another_case()
    {
        // ODataLib matches option names case-insensitively, so $FILTER filters and the next link keeps it.
        await using var shop = await ShopFactory.StartAsync(bulkProducts: 248);
        var client = shop.Client();

        using var first = await GetAsync(client, "/odata/Products?$FILTER=" + Uri.EscapeDataString("Price lt 1.5") + "&$OrderBy=Name");
        Query(NextLink(first)!).Should().Contain("$filter=Price%20lt%201.5").And.Contain("$orderby=Name");
        using var second = await GetAsync(client, NextLink(first)!);

        Items(first).Should().HaveCount(100);
        Items(first)[0].GetProperty("Name").GetString().Should().Be("Bulk001");
        Items(second).Should().HaveCount(100);
        Items(second).Should().AllSatisfy(e => e.GetProperty("Price").GetDouble().Should().Be(1.0));
        NextLink(second).Should().BeNull();
    }

    [Fact]
    public async Task Client_top_larger_than_page()
    {
        await using var shop = await ShopFactory.StartAsync(bulkProducts: 248);
        var client = shop.Client();

        using var first = await GetAsync(client, "/odata/Products?$top=150");
        Items(first).Should().HaveCount(100);
        Query(NextLink(first)!).Should().Contain("$top=50").And.Contain("$skip=100");

        using var second = await GetAsync(client, NextLink(first)!);
        Items(second).Should().HaveCount(50);
        NextLink(second).Should().BeNull();
    }

    [Fact]
    public async Task Top_zero_with_count()
    {
        await using var shop = await ShopFactory.StartAsync(bulkProducts: 248);

        using var page = await GetAsync(shop.Client(), "/odata/Products?$top=0&$count=true");

        Items(page).Should().BeEmpty();
        page.RootElement.GetProperty("@odata.count").GetInt64().Should().Be(TenantOneProducts);
        NextLink(page).Should().BeNull();
    }

    [Fact]
    public async Task Skip_past_end()
    {
        await using var shop = await ShopFactory.StartAsync(bulkProducts: 248);

        using var page = await GetAsync(shop.Client(), "/odata/Products?$skip=10000");

        Items(page).Should().BeEmpty();
        NextLink(page).Should().BeNull();
    }

    [Fact]
    public async Task Count_ignores_paging()
    {
        await using var shop = await ShopFactory.StartAsync(bulkProducts: 248);

        using var page = await GetAsync(shop.Client(), "/odata/Products?$top=5&$skip=3&$count=true");

        Items(page).Should().HaveCount(5);
        page.RootElement.GetProperty("@odata.count").GetInt64().Should().Be(TenantOneProducts);
    }

    [Fact]
    public async Task Count_segment_is_plain_text()
    {
        await using var shop = await ShopFactory.StartAsync(bulkProducts: 248);

        var response = await shop.Client().GetAsync("/odata/Products/$count", Ct);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        response.Content.Headers.ContentType!.MediaType.Should().Be("text/plain");
        (await response.Content.ReadAsStringAsync(Ct)).Should().Be("250");
    }

    [Fact]
    public async Task Count_segment_applies_the_filter()
    {
        await using var shop = await ShopFactory.StartAsync(bulkProducts: 248);

        var response = await shop.Client().GetAsync("/odata/Products/$count?$filter=" + Uri.EscapeDataString("Price lt 1.5"), Ct);

        (await response.Content.ReadAsStringAsync(Ct)).Should().Be("200");
    }

    [Fact]
    public async Task Count_of_a_navigation()
    {
        await using var shop = await ShopFactory.StartAsync();
        var client = shop.Client();

        var segment = await client.GetAsync("/odata/Categories(1)/Products/$count", Ct);
        using var option = await GetAsync(client, "/odata/Categories(1)/Products?$count=true");

        (await segment.Content.ReadAsStringAsync(Ct)).Should().Be("2");
        option.RootElement.GetProperty("@odata.count").GetInt64().Should().Be(2);
    }

    [Fact]
    public async Task Count_segment_is_challenged_when_anonymous()
    {
        await using var shop = await ShopFactory.StartAsync();

        var response = await shop.Client(user: null).GetAsync("/odata/Products/$count", Ct);

        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Theory]
    [InlineData("$top=3000000000", "$top")]
    [InlineData("$skip=3000000000", "$skip")]
    [InlineData("$top=-1", "top")]
    [InlineData("$skip=-1", "skip")]
    public async Task Out_of_range_paging_is_400(string query, string named)
    {
        await using var shop = await ShopFactory.StartAsync();

        var response = await shop.Client().GetAsync("/odata/Products?" + query, Ct);

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await response.Content.ReadAsStringAsync(Ct)).Should().Contain(named);
    }

    private static async Task<JsonDocument> GetAsync(HttpClient client, string url)
    {
        var response = await client.GetAsync(url, Ct);
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        return await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(Ct), cancellationToken: Ct);
    }

    private static List<JsonElement> Items(JsonDocument json)
        => [.. json.RootElement.GetProperty("value").EnumerateArray()];

    private static string? NextLink(JsonDocument json)
        => json.RootElement.TryGetProperty("@odata.nextLink", out var link) ? link.GetString() : null;

    private static string Query(string link) => new Uri(link).Query;
}
