using System.Net;
using System.Text.Json;
using LittleMonkeyGene.Testing;

namespace LittleMonkeyGene.OData.Tests.Http;

/// <summary>
/// <c>$expand</c> through Core's guarded projection: collections and references written inline, the hook filters of
/// every expanded type applied at its place, <c>$select</c> at every level, and ETags on expanded entities.
/// </summary>
public sealed class ExpandTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Expand_writes_a_collection_inline()
    {
        await using var host = await SalesHost.StartAsync();

        var response = await host.Client.GetAsync("/odata/Customers(1)?$expand=Addresses", Ct);

        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync(Ct));
        using var json = await Json(response);
        json.RootElement.GetProperty("Addresses").EnumerateArray().Select(a => a.GetProperty("City").GetString())
            .Should().Equal("Amsterdam", "Utrecht");
    }

    [Fact]
    public async Task Expand_writes_a_reference_and_null_for_a_hidden_one()
    {
        await using var host = await SalesHost.StartAsync();

        var response = await host.Client.GetAsync("/odata/Orders(1)/Lines?$expand=Item", Ct);

        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync(Ct));
        using var json = await Json(response);
        var lines = json.RootElement.GetProperty("value").EnumerateArray().ToList();
        lines.Select(l => l.GetProperty("Id").GetInt32()).Should().Equal(1, 2, 3);
        lines[0].GetProperty("Item").GetProperty("Name").GetString().Should().Be("Bolt");
        lines[1].GetProperty("Item").ValueKind.Should().Be(JsonValueKind.Null);
        lines[2].GetProperty("Item").ValueKind.Should().Be(JsonValueKind.Null);
    }

    [Fact]
    public async Task Expand_two_levels()
    {
        await using var host = await SalesHost.StartAsync();

        var response = await host.Client.GetAsync("/odata/Orders(1)?$expand=Lines($expand=Allocations)", Ct);

        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync(Ct));
        using var json = await Json(response);
        var lines = json.RootElement.GetProperty("Lines").EnumerateArray().ToList();
        lines.Select(l => l.GetProperty("Id").GetInt32()).Should().Equal(1, 2, 3);
        lines[0].GetProperty("Allocations").EnumerateArray().Select(a => a.GetProperty("Quantity").GetInt32())
            .Should().Equal(Enumerable.Range(1, 20));
        lines[0].TryGetProperty("Allocations@odata.nextLink", out _).Should().BeTrue();
        lines[1].GetProperty("Allocations").GetArrayLength().Should().Be(0);
    }

    [Fact]
    public async Task Select_and_expand_together_write_only_the_selection_and_the_expansion()
    {
        await using var host = await SalesHost.StartAsync();

        var plain = await host.Client.GetAsync("/odata/Orders(1)", Ct);
        var response = await host.Client.GetAsync("/odata/Orders(1)?$select=Number&$expand=Lines", Ct);

        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync(Ct));
        using var json = await Json(response);
        json.RootElement.EnumerateObject().Select(p => p.Name)
            .Should().BeEquivalentTo("@odata.context", "@odata.etag", "Id", "Number", "Lines");
        json.RootElement.GetProperty("Number").GetString().Should().Be("A-01");
        json.RootElement.GetProperty("Lines").GetArrayLength().Should().Be(3);
        response.Headers.ETag.Should().NotBeNull();
        response.Headers.ETag!.ToString().Should().Be(plain.Headers.ETag!.ToString());
        json.RootElement.GetProperty("@odata.etag").GetString().Should().Be(plain.Headers.ETag.ToString());
    }

    [Fact]
    public async Task Expanded_entities_carry_etags()
    {
        await using var host = await SalesHost.StartAsync();

        var plain = await host.Client.GetAsync("/odata/Orders(1)", Ct);
        var response = await host.Client.GetAsync("/odata/Customers(1)?$expand=Orders", Ct);

        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync(Ct));
        using var json = await Json(response);
        var orders = json.RootElement.GetProperty("Orders").EnumerateArray().ToList();
        orders.Should().HaveCount(20);
        orders.Should().AllSatisfy(o => o.TryGetProperty("@odata.etag", out _).Should().BeTrue());
        orders[0].GetProperty("Id").GetInt32().Should().Be(1);
        orders[0].GetProperty("@odata.etag").GetString().Should().Be(plain.Headers.ETag!.ToString());
    }

    [Fact]
    public async Task Expanded_entities_carry_etags_from_shadow_tokens()
    {
        await using var host = await LedgerHost.StartAsync();

        var response = await host.Client.GetAsync("/odata/Accounts(1)?$expand=Postings", Ct);

        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync(Ct));
        using var json = await Json(response);
        var postings = json.RootElement.GetProperty("Postings").EnumerateArray().ToList();
        postings.Should().HaveCount(2);
        foreach (var posting in postings)
        {
            var plain = await host.Client.GetAsync($"/odata/Postings({posting.GetProperty("Id").GetInt32()})", Ct);
            posting.GetProperty("@odata.etag").GetString().Should().Be(plain.Headers.ETag!.ToString());
        }
    }

    [Fact]
    public async Task Context_url_reflects_the_expansion()
    {
        await using var host = await SalesHost.StartAsync();

        var response = await host.Client.GetAsync("/odata/Customers?$expand=Addresses", Ct);

        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync(Ct));
        using var json = await Json(response);
        json.RootElement.GetProperty("@odata.context").GetString().Should().EndWith("$metadata#Customers(Addresses())");
    }

    [Fact]
    public async Task Navigation_named_in_select_without_expand_is_400()
    {
        await using var host = await SalesHost.StartAsync();

        var response = await host.Client.GetAsync("/odata/Orders(1)?$select=Number,Lines", Ct);

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest, await response.Content.ReadAsStringAsync(Ct));
        using var json = await Json(response);
        json.RootElement.GetProperty("error").GetProperty("message").GetString()
            .Should().Be("$select: 'Lines' is not supported; only properties can be selected.");
        host.Sql.Should().BeEmpty();
    }

    [Fact]
    public async Task Navigation_named_in_select_and_expanded_is_written()
    {
        await using var host = await SalesHost.StartAsync();

        var response = await host.Client.GetAsync("/odata/Orders(1)?$select=Number,Lines&$expand=Lines", Ct);

        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync(Ct));
        using var json = await Json(response);
        json.RootElement.GetProperty("Number").GetString().Should().Be("A-01");
        json.RootElement.GetProperty("Lines").GetArrayLength().Should().Be(3);
    }

    [Fact]
    public async Task Navigation_named_in_a_nested_select_without_its_expand_is_400()
    {
        await using var host = await SalesHost.StartAsync();

        var response = await host.Client.GetAsync("/odata/Customers(1)?$expand=Orders($select=Number,Lines)", Ct);

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest, await response.Content.ReadAsStringAsync(Ct));
        using var json = await Json(response);
        json.RootElement.GetProperty("error").GetProperty("message").GetString()
            .Should().Be("$select: 'Lines' is not supported; only properties can be selected.");
    }

    [Fact]
    public async Task Expanded_read_of_a_missing_key_is_404_as_without_expand()
    {
        await using var host = await SalesHost.StartAsync();

        var response = await host.Client.GetAsync("/odata/Customers(99)?$expand=Orders", Ct);

        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
        using var json = await Json(response);
        json.RootElement.GetProperty("error").GetProperty("message").GetString().Should().Be("There is no Customers with key 99.");
    }

    [Fact]
    public async Task Reads_without_expand_are_unchanged()
    {
        await using var host = await SalesHost.StartAsync();

        var response = await host.Client.GetAsync("/odata/Orders?$select=Number", Ct);

        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync(Ct));
        var sql = host.Sql.Should().ContainSingle().Subject;
        sql.Should().NotContain("ROW_NUMBER");
        sql.Should().MatchRegex(SqlPatterns.IdentifierPattern("Version"));
        sql.Should().MatchRegex(SqlPatterns.IdentifierPattern("Placed"));
    }

    private static async Task<JsonDocument> Json(HttpResponseMessage response)
        => await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(Ct), cancellationToken: Ct);
}
