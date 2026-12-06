using System.Net;
using System.Text.Json;
using LittleMonkeyGene.OData.Tests.Models;

namespace LittleMonkeyGene.OData.Tests.Http;

/// <summary>
/// Paths through keys and collection navigations of any length: each place is filtered, and one existence check on the
/// deepest keyed entity before the end decides <c>404</c>.
/// </summary>
public sealed class NavigationPathTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Two_hop_collection_path_lists_the_children()
    {
        await using var host = await LedgerHost.StartAsync(seed: Wider);

        var response = await host.Client.GetAsync("/odata/Branches(1)/Accounts(1)/Postings", Ct);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        using var json = await Json(response);
        Ids(json).Order().Should().Equal(1, 2);
    }

    [Fact]
    public async Task Key_at_the_end_of_a_path_reads_one_entity()
    {
        await using var host = await LedgerHost.StartAsync(seed: Wider);

        var response = await host.Client.GetAsync("/odata/Branches(1)/Accounts(1)/Postings(2)", Ct);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        response.Headers.ETag.Should().NotBeNull();
        using var json = await Json(response);
        json.RootElement.GetProperty("Id").GetInt32().Should().Be(2);
        json.RootElement.GetProperty("Amount").GetInt32().Should().Be(7);
    }

    [Fact]
    public async Task Key_at_the_end_under_another_parent_is_404()
    {
        await using var host = await LedgerHost.StartAsync(seed: Wider);

        var response = await host.Client.GetAsync("/odata/Branches(1)/Accounts(1)/Postings(4)", Ct);

        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await ErrorOf(response)).Message.Should().Be("There is no Postings with key 4.");
    }

    [Fact]
    public async Task Missing_middle_key_is_404_naming_it()
    {
        await using var host = await LedgerHost.StartAsync(seed: Wider);

        var response = await host.Client.GetAsync("/odata/Branches(1)/Accounts(99)/Postings", Ct);

        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await ErrorOf(response)).Message.Should().Be("There is no Accounts with key 99.");
    }

    [Fact]
    public async Task Hidden_middle_entity_is_404_like_a_missing_one()
    {
        await using var host = await LedgerHost.StartAsync(seed: Wider);

        var hidden = await host.Client.GetAsync("/odata/Branches(1)/Accounts(3)/Postings", Ct);
        var missing = await host.Client.GetAsync("/odata/Branches(1)/Accounts(99)/Postings", Ct);

        hidden.StatusCode.Should().Be(HttpStatusCode.NotFound);
        var hiddenError = await ErrorOf(hidden);
        hiddenError.Message.Should().Be("There is no Accounts with key 3.");
        hiddenError.Code.Should().Be((await ErrorOf(missing)).Code);
    }

    [Fact]
    public async Task Middle_key_of_another_parent_is_404()
    {
        await using var host = await LedgerHost.StartAsync(seed: Wider);

        var response = await host.Client.GetAsync("/odata/Branches(1)/Accounts(4)/Postings", Ct);

        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
        var body = await response.Content.ReadAsStringAsync(Ct);
        body.Should().NotContain("\"value\"");
        using var json = JsonDocument.Parse(body);
        json.RootElement.GetProperty("error").GetProperty("message").GetString().Should().Be("There is no Accounts with key 4.");
    }

    [Fact]
    public async Task Count_under_a_hidden_middle_entity_is_404()
    {
        await using var host = await LedgerHost.StartAsync(seed: Wider);

        var segment = await host.Client.GetAsync("/odata/Branches(1)/Accounts(3)/Postings/$count", Ct);
        var option = await host.Client.GetAsync("/odata/Branches(1)/Accounts(3)/Postings?$count=true", Ct);

        segment.StatusCode.Should().Be(HttpStatusCode.NotFound);
        option.StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task Query_options_apply_at_the_end_of_the_path()
    {
        await using var host = await LedgerHost.StartAsync(seed: Wider);

        var response = await host.Client.GetAsync(
            "/odata/Branches(1)/Accounts(1)/Postings?$filter=Amount gt 5&$orderby=Amount desc&$select=Amount&$count=true",
            Ct);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        using var json = await Json(response);
        var value = json.RootElement.GetProperty("value");
        value.EnumerateArray().Select(e => e.GetProperty("Amount").GetInt32()).Should().Equal(7);
        json.RootElement.GetProperty("@odata.count").GetInt64().Should().Be(1);
        value[0].EnumerateObject().Select(p => p.Name).Should().BeEquivalentTo("@odata.etag", "Id", "Amount");
    }

    [Fact]
    public async Task Count_segment_at_the_end_of_a_path()
    {
        await using var host = await LedgerHost.StartAsync(seed: Wider);

        var response = await host.Client.GetAsync("/odata/Branches(1)/Accounts(1)/Postings/$count", Ct);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        response.Content.Headers.ContentType!.MediaType.Should().Be("text/plain");
        (await response.Content.ReadAsStringAsync(Ct)).Should().Be("2");
    }

    [Fact]
    public async Task Next_link_of_a_path_keeps_the_path()
    {
        await using var host = await LedgerHost.StartAsync(seed: Wider, configure: o => o.PageSize = 1);

        var first = await host.Client.GetAsync("/odata/Branches(1)/Accounts(1)/Postings", Ct);

        first.StatusCode.Should().Be(HttpStatusCode.OK);
        string link;
        using (var json = await Json(first))
        {
            Ids(json).Should().Equal(1);
            link = json.RootElement.GetProperty("@odata.nextLink").GetString()!;
        }

        var next = new Uri(link);
        next.AbsolutePath.Should().Be("/odata/Branches(1)/Accounts(1)/Postings");
        Uri.UnescapeDataString(next.Query).Should().Be("?$skip=1");

        var second = await host.Client.GetAsync(link, Ct);

        second.StatusCode.Should().Be(HttpStatusCode.OK);
        using (var json = await Json(second))
        {
            Ids(json).Should().Equal(2);
            json.RootElement.TryGetProperty("@odata.nextLink", out _).Should().BeFalse();
        }
    }

    /// <summary>
    /// Adds a hidden account in branch 1 and a visible account in no branch, each with a posting, with explicit keys.
    /// </summary>
    private static void Wider(LedgerContext context)
    {
        var hidden = new Account { Id = 3, Name = "Hidden", Version = Guid.NewGuid(), BranchId = 1 };
        var other = new Account { Id = 4, Name = "Other", Version = Guid.NewGuid() };
        context.Accounts.AddRange(hidden, other);
        var three = new Posting { Id = 3, AccountId = 3, Amount = 9 };
        var four = new Posting { Id = 4, AccountId = 4, Amount = 11 };
        context.Postings.AddRange(three, four);
        context.Entry(three).Property("Stamp").CurrentValue = 3L;
        context.Entry(four).Property("Stamp").CurrentValue = 4L;
    }

    private static async Task<JsonDocument> Json(HttpResponseMessage response)
        => await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(Ct), cancellationToken: Ct);

    private static List<int> Ids(JsonDocument json)
        => [.. json.RootElement.GetProperty("value").EnumerateArray().Select(e => e.GetProperty("Id").GetInt32())];

    private static async Task<(string? Code, string? Message)> ErrorOf(HttpResponseMessage response)
    {
        response.Content.Headers.ContentType!.MediaType.Should().Be("application/json");
        using var json = await Json(response);
        var error = json.RootElement.GetProperty("error");
        return (error.GetProperty("code").GetString(), error.GetProperty("message").GetString());
    }
}
