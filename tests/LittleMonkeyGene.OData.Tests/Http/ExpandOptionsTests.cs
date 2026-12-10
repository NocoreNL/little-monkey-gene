using System.Net;
using System.Text.Json;
using LittleMonkeyGene.Testing;

namespace LittleMonkeyGene.OData.Tests.Http;

/// <summary>
/// The options inside <c>$expand</c>: <c>$filter</c>, <c>$orderby</c>, <c>$top</c>, <c>$skip</c> and <c>$count</c>,
/// guarded like their top-level forms.
/// </summary>
public sealed class ExpandOptionsTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Nested_filter_combines_with_hook_filters()
    {
        await using var host = await SalesHost.StartAsync();

        using var json = await GetAsync(host, "/odata/Customers(1)?$expand=Addresses($filter=City ne 'Utrecht')");

        json.RootElement.GetProperty("Addresses").EnumerateArray().Select(a => a.GetProperty("City").GetString())
            .Should().Equal("Amsterdam");
    }

    [Fact]
    public async Task Nested_filter_with_any_is_guarded()
    {
        await using var host = await SalesHost.StartAsync();

        var filter = Uri.EscapeDataString("Allocations/any(a: a/Quantity eq 0)");
        using var json = await GetAsync(host, $"/odata/Orders(1)?$expand=Lines($filter={filter})");

        json.RootElement.GetProperty("Lines").GetArrayLength().Should().Be(0);
    }

    [Fact]
    public async Task Nested_orderby_and_top()
    {
        await using var host = await SalesHost.StartAsync();

        using var json = await GetAsync(host, "/odata/Customers(1)?$expand=Orders($orderby=Number desc;$top=3)");

        Numbers(json).Should().Equal("A-25", "A-24", "A-23");
    }

    [Fact]
    public async Task Nested_skip()
    {
        await using var host = await SalesHost.StartAsync();

        using var json = await GetAsync(host, "/odata/Customers(1)?$expand=Orders($orderby=Number;$skip=22)");

        Numbers(json).Should().Equal("A-23", "A-24", "A-25");
    }

    [Theory]
    [InlineData("desc", new[] { 1, 3, 2 })]
    [InlineData("asc", new[] { 3, 1, 2 })]
    public async Task Ordering_by_a_hidden_reference_does_not_reveal_it(string direction, int[] ids)
    {
        await using var host = await SalesHost.StartAsync();

        using var json = await GetAsync(host, $"/odata/Orders(1)?$expand=Lines($orderby=Item/Name {direction};$expand=Item)");

        var lines = json.RootElement.GetProperty("Lines").EnumerateArray().ToList();
        lines.Select(l => l.GetProperty("Id").GetInt32()).Should().Equal(ids);
        lines.Single(l => l.GetProperty("Id").GetInt32() == 2).GetProperty("Item").ValueKind.Should().Be(JsonValueKind.Null);
    }

    [Fact]
    public async Task Nested_filter_on_a_utc_date_time_offset()
    {
        await using var host = await SalesHost.StartAsync();

        using var json = await GetAsync(host, "/odata/Customers(1)?$expand=Orders($filter=Placed eq 2026-01-03T12:00:00Z)");

        Numbers(json).Should().Equal("A-03");
    }

    [Fact]
    public async Task Nested_filter_accepts_a_non_utc_offset()
    {
        // The same instant as A-03's Placed, written at +01:00.
        await using var host = await SalesHost.StartAsync();

        using var json = await GetAsync(host, "/odata/Customers(1)?$expand=Orders($filter=Placed eq 2026-01-03T13:00:00%2B01:00)");

        Numbers(json).Should().Equal("A-03");
    }

    [Fact]
    public async Task Top_level_filter_accepts_a_non_utc_offset()
    {
        // The nested test's literal in a top-level $filter, which takes the same literal path.
        await using var host = await SalesHost.StartAsync();

        using var json = await GetAsync(host, "/odata/Orders?$filter=Placed eq 2026-01-03T13:00:00%2B01:00&$select=Number");

        json.RootElement.GetProperty("value").EnumerateArray().Select(o => o.GetProperty("Number").GetString())
            .Should().Equal("A-03");
    }

    [Fact]
    public async Task Nested_count_ignores_paging_but_not_filters()
    {
        await using var host = await SalesHost.StartAsync();

        using var json = await GetAsync(host, "/odata/Customers(1)?$expand=Addresses($count=true;$top=1)");

        json.RootElement.GetProperty("Addresses@odata.count").GetInt32().Should().Be(2);
        json.RootElement.GetProperty("Addresses").GetArrayLength().Should().Be(1);

        // Berlin is hidden by the hook filter and Utrecht by the client's filter: only Amsterdam is counted.
        var filter = Uri.EscapeDataString("City ne 'Utrecht'");
        using var filtered = await GetAsync(host, $"/odata/Customers(1)?$expand=Addresses($count=true;$filter={filter};$top=1)");

        filtered.RootElement.GetProperty("Addresses@odata.count").GetInt32().Should().Be(1);
        filtered.RootElement.GetProperty("Addresses").EnumerateArray().Select(a => a.GetProperty("City").GetString()).Should().Equal("Amsterdam");
    }

    [Fact]
    public async Task Nested_count_on_an_empty_collection_is_zero()
    {
        await using var host = await SalesHost.StartAsync();

        using var json = await GetAsync(host, "/odata/Customers(2)?$expand=Addresses($count=true)");

        json.RootElement.GetProperty("Addresses@odata.count").GetInt32().Should().Be(0);
        json.RootElement.GetProperty("Addresses").GetArrayLength().Should().Be(0);
    }

    [Theory]
    [InlineData("$filter=Id gt 0")]
    [InlineData("$orderby=Id")]
    [InlineData("$top=1")]
    [InlineData("$skip=1")]
    [InlineData("$count=true")]
    public async Task Options_on_a_reference_are_refused(string option)
    {
        await using var host = await SalesHost.StartAsync();

        var response = await host.Client.GetAsync($"/odata/Orders(1)?$expand=Customer({option})", Ct);

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        using var json = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(Ct), cancellationToken: Ct);
        json.RootElement.GetProperty("error").GetProperty("message").GetString()
            .Should().Be("$expand: 'Customer' is a single entity; nested $filter, $orderby, $top, $skip and $count apply to collections.");
    }

    private static async Task<JsonDocument> GetAsync(SalesHost host, string url)
    {
        var response = await host.Client.GetAsync(url, Ct);
        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync(Ct));
        return await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(Ct), cancellationToken: Ct);
    }

    private static List<string?> Numbers(JsonDocument json)
        => [.. json.RootElement.GetProperty("Orders").EnumerateArray().Select(o => o.GetProperty("Number").GetString())];
}
