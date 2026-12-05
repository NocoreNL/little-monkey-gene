using System.Net;
using System.Text;
using System.Text.Json;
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
    public async Task Put_key_mismatch_is_400()
    {
        await using var host = await LedgerHost.StartAsync();

        var response = await PutAsync(host, "/odata/Accounts(1)", """{"Id":2,"Name":"N","Balance":1}""");

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await MessageOf(response)).Should().Be("The key property 'Id' in the body does not match the key in the URL.");
    }

    [Fact]
    public async Task Put_with_the_key_in_the_body()
    {
        await using var host = await LedgerHost.StartAsync();

        var response = await PutAsync(host, "/odata/Accounts(1)", """{"Id":1,"Name":"N","Balance":1}""");

        response.StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await AccountAsync(host, 1)).Name.Should().Be("N");
    }

    private static async Task<HttpResponseMessage> PutAsync(LedgerHost host, string url, string json, string? ifMatch = null)
    {
        using var request = new HttpRequestMessage(HttpMethod.Put, url)
        {
            Content = new StringContent(json, Encoding.UTF8, "application/json"),
        };
        if (ifMatch is not null)
        {
            request.Headers.TryAddWithoutValidation("If-Match", ifMatch).Should().BeTrue();
        }

        return await host.Client.SendAsync(request, Ct);
    }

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
