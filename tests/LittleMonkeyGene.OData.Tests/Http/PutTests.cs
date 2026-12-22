using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;

namespace LittleMonkeyGene.OData.Tests.Http;

public sealed class PutTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Put_sets_absent_nullable_and_value_properties_to_their_defaults()
    {
        await using var host = await LedgerHost.StartAsync();
        await host.InScopeAsync(c => c.Accounts.Where(a => a.Id == 1)
            .ExecuteUpdateAsync(s => s.SetProperty(a => a.Limit, 5), Ct));

        var response = await PutAsync(host, "/odata/Accounts(1)", """{"Name":"Renamed"}""");

        response.StatusCode.Should().Be(HttpStatusCode.NoContent);
        var account = await AccountAsync(host, 1);
        account.Name.Should().Be("Renamed");
        account.Balance.Should().Be(0);
        account.Limit.Should().BeNull();
    }

    [Fact]
    public async Task Put_without_a_required_string_is_400()
    {
        await using var host = await LedgerHost.StartAsync();

        var response = await PutAsync(host, "/odata/Accounts(1)", """{"Balance":3}""");

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await MessageOf(response)).Should().Be("The property 'Name' cannot be left out of a PUT: it has no default.");
        var account = await AccountAsync(host, 1);
        account.Balance.Should().Be(10);
        account.Name.Should().Be("First");
    }

    [Fact]
    public async Task Put_keeps_what_odata_does_not_expose()
    {
        await using var host = await LedgerHost.StartAsync();
        await host.InScopeAsync(c => c.Accounts.Where(a => a.Id == 1)
            .ExecuteUpdateAsync(s => s.SetProperty(a => a.Note, "kept"), Ct));
        var stamp = await StampAsync(host);

        var account = await PutAsync(host, "/odata/Accounts(1)", """{"Name":"N","Balance":1}""");
        var posting = await PutAsync(host, "/odata/Postings(1)", """{"AccountId":1,"Amount":9}""");

        account.StatusCode.Should().Be(HttpStatusCode.NoContent);
        posting.StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await AccountAsync(host, 1)).Note.Should().Be("kept");
        (await StampAsync(host)).Should().Be(stamp + 1);
    }

    [Fact]
    public async Task Put_with_etag_and_stale_etag()
    {
        await using var host = await LedgerHost.StartAsync();
        var etag = (await host.Client.GetAsync("/odata/Accounts(1)", Ct)).Headers.ETag!.ToString();

        var ok = await PutAsync(host, "/odata/Accounts(1)", """{"Name":"A","Balance":1}""", etag);
        var stale = await PutAsync(host, "/odata/Accounts(1)", """{"Name":"B","Balance":2}""", etag);

        ok.StatusCode.Should().Be(HttpStatusCode.NoContent);
        stale.StatusCode.Should().Be(HttpStatusCode.PreconditionFailed);
        (await AccountAsync(host, 1)).Name.Should().Be("A");
    }

    [Fact]
    public async Task Put_on_composite_key()
    {
        await using var host = await LedgerHost.StartAsync();

        var response = await PutAsync(host, "/odata/LineItems(OrderNo=1,LineNo=2)", """{"Text":"new"}""");

        response.StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await host.InScopeAsync(c => c.LineItems.AsNoTracking().Where(l => l.OrderNo == 1 && l.LineNo == 2).Select(l => l.Text).SingleAsync(Ct)))
            .Should().Be("new");
    }

    [Fact]
    public async Task Put_key_in_the_body_is_ignored()
    {
        await using var host = await LedgerHost.StartAsync();

        var response = await PutAsync(host, "/odata/Accounts(1)", """{"Id":2,"Name":"N","Balance":1}""");

        // OData 4.01 §11.4.3: a key in an update's body is ignored, even one that differs from the URL's.
        response.StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await AccountAsync(host, 1)).Name.Should().Be("N");
        (await host.InScopeAsync(c => c.Accounts.AsNoTracking().SingleAsync(a => a.Id == 2, Ct))).Name.Should().Be("Hidden");
    }

    [Fact]
    public async Task Put_of_a_read_body_sent_back_verbatim()
    {
        await using var host = await LedgerHost.StartAsync();
        var read = await host.Client.GetAsync("/odata/Accounts(1)", Ct);
        var body = JsonNode.Parse(await read.Content.ReadAsStringAsync(Ct))!.AsObject();
        body.Should().ContainKeys("@odata.context", "@odata.etag", "Id", "Version");
        body["Name"] = "Replaced";
        body["Balance"] = 7;

        var response = await PutAsync(host, "/odata/Accounts(1)", body.ToJsonString(), read.Headers.ETag!.ToString());

        response.StatusCode.Should().Be(HttpStatusCode.NoContent);
        var account = await AccountAsync(host, 1);
        account.Name.Should().Be("Replaced");
        account.Balance.Should().Be(7);
        account.BranchId.Should().Be(1);
        account.Version.Should().NotBe(Models.LedgerSeed.FirstVersion, "the update hook stamps a new token");
    }

    [Fact]
    public async Task Put_ignores_and_keeps_read_only_and_generated_properties()
    {
        await using var host = await LedgerHost.StartAsync();

        var branch = await PutAsync(host, "/odata/Branches(1)", """{"Name":"Renamed","Region":"South"}""");
        var memo = await PutAsync(host, "/odata/Memos(1)", """{"Text":"replaced","Revision":9}""");

        branch.StatusCode.Should().Be(HttpStatusCode.NoContent);
        memo.StatusCode.Should().Be(HttpStatusCode.NoContent);
        var saved = await host.InScopeAsync(c => c.Branches.AsNoTracking().SingleAsync(b => b.Id == 1, Ct));
        saved.Name.Should().Be("Renamed");
        saved.Region.Should().Be("North");
        (await host.InScopeAsync(c => c.Memos.AsNoTracking().SingleAsync(m => m.Id == 1, Ct))).Text.Should().Be("replaced");
    }

    [Fact]
    public async Task Put_ignores_and_keeps_database_default_and_update_only_generated_values()
    {
        await using var host = await LedgerHost.StartAsync();

        var given = await PutAsync(host, "/odata/Memos(1)", """{"Text":"replaced","Priority":7,"Stamped":"2020-01-02T03:04:05Z"}""");
        var left = await PutAsync(host, "/odata/Memos(1)", """{"Text":"again"}""");

        given.StatusCode.Should().Be(HttpStatusCode.NoContent);
        left.StatusCode.Should().Be(HttpStatusCode.NoContent);
        var memo = await host.InScopeAsync(c => c.Memos.AsNoTracking().SingleAsync(m => m.Id == 1, Ct));
        memo.Text.Should().Be("again");
        memo.Priority.Should().Be(3, "a PUT neither takes nor resets a generated value");
        memo.Stamped.Should().BeNull();
    }

    [Fact]
    public async Task Put_with_if_match_star_on_a_missing_row_is_412()
    {
        await using var host = await LedgerHost.StartAsync();

        var response = await PutAsync(host, "/odata/Accounts(99)", """{"Name":"N","Balance":1}""", ifMatch: "*");

        response.StatusCode.Should().Be(HttpStatusCode.PreconditionFailed);
        (await MessageOf(response)).Should().Be("There is no Accounts with key 99.");
    }

    [Fact]
    public async Task Put_with_return_minimal_is_204_with_the_preference_applied()
    {
        await using var host = await LedgerHost.StartAsync();
        using var request = new HttpRequestMessage(HttpMethod.Put, "/odata/Accounts(1)")
        {
            Content = new StringContent("""{"Name":"N","Balance":1}""", Encoding.UTF8, "application/json"),
        };
        request.Headers.TryAddWithoutValidation("Prefer", "return=minimal").Should().BeTrue();

        var response = await host.Client.SendAsync(request, Ct);

        response.StatusCode.Should().Be(HttpStatusCode.NoContent);
        response.Headers.GetValues("Preference-Applied").Should().Equal("return=minimal");
    }

    [Fact]
    public async Task Put_with_the_key_in_the_body()
    {
        await using var host = await LedgerHost.StartAsync();

        var response = await PutAsync(host, "/odata/Accounts(1)", """{"Id":1,"Name":"N","Balance":1}""");

        response.StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await AccountAsync(host, 1)).Name.Should().Be("N");
    }

    [Fact]
    public async Task Put_on_an_entity_with_an_alternate_key_keeps_it()
    {
        await using var host = await SalesHost.StartAsync();

        var response = await PutAsync(host.Client, "/odata/Customers(1)", "{}");

        // A replace keeps every key, alternate keys included, as the core's replace does (#45).
        response.StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await CustomerNameAsync(host, 1)).Should().Be("Ada");
    }

    [Fact]
    public async Task Put_of_a_read_body_with_an_alternate_key_sent_back_verbatim()
    {
        await using var host = await SalesHost.StartAsync();
        var read = await host.Client.GetAsync("/odata/Customers(1)", Ct);
        var body = JsonNode.Parse(await read.Content.ReadAsStringAsync(Ct))!.AsObject();
        body.Should().ContainKeys("Id", "Name");

        var response = await PutAsync(host.Client, "/odata/Customers(1)", body.ToJsonString());

        response.StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await CustomerNameAsync(host, 1)).Should().Be("Ada");
    }

    [Fact]
    public async Task Put_ignores_a_changed_alternate_key_in_the_body()
    {
        await using var host = await SalesHost.StartAsync();

        var response = await PutAsync(host.Client, "/odata/Customers(1)", """{"Name":"Other"}""");

        // Like the primary key in an update's body (OData 4.01 §11.4.3), an alternate key in a PUT body is ignored; a
        // PATCH that sends one is refused as part of the key.
        response.StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await CustomerNameAsync(host, 1)).Should().Be("Ada");
    }

    private static Task<HttpResponseMessage> PutAsync(LedgerHost host, string url, string json, string? ifMatch = null)
        => PutAsync(host.Client, url, json, ifMatch);

    private static async Task<HttpResponseMessage> PutAsync(HttpClient client, string url, string json, string? ifMatch = null)
    {
        using var request = new HttpRequestMessage(HttpMethod.Put, url)
        {
            Content = new StringContent(json, Encoding.UTF8, "application/json"),
        };
        if (ifMatch is not null)
        {
            request.Headers.TryAddWithoutValidation("If-Match", ifMatch).Should().BeTrue();
        }

        return await client.SendAsync(request, Ct);
    }

    private static Task<string> CustomerNameAsync(SalesHost host, int id)
        => host.InScopeAsync(c => c.Customers.AsNoTracking().Where(x => x.Id == id).Select(x => x.Name).SingleAsync(Ct));

    private static Task<Models.Account> AccountAsync(LedgerHost host, int id)
        => host.InScopeAsync(c => c.Accounts.AsNoTracking().SingleAsync(a => a.Id == id, Ct));

    private static Task<long> StampAsync(LedgerHost host)
        => host.InScopeAsync(c => c.Postings.Where(p => p.Id == 1).Select(p => EF.Property<long>(p, "Stamp")).SingleAsync(Ct));

    private static async Task<string?> MessageOf(HttpResponseMessage response)
    {
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct));
        return json.RootElement.GetProperty("error").GetProperty("message").GetString();
    }
}
