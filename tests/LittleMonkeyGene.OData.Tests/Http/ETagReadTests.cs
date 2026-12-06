using System.Net;
using System.Text;
using System.Text.Json;
using LittleMonkeyGene.Testing;

namespace LittleMonkeyGene.OData.Tests.Http;

public sealed class ETagReadTests
{
    private const string Annotation = "@odata.etag";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Key_read_sends_the_etag_header_and_annotation()
    {
        await using var host = await LedgerHost.StartAsync();

        var response = await host.Client.GetAsync("/odata/Accounts(1)", Ct);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var header = ETagOf(response);
        header.Should().StartWith("W/\"").And.EndWith("\"");
        using var json = await Json(response);
        json.RootElement.GetProperty(Annotation).GetString().Should().Be(header);
    }

    [Fact]
    public async Task Feed_carries_an_etag_per_entity()
    {
        await using var host = await LedgerHost.StartAsync();

        var response = await host.Client.GetAsync("/odata/Accounts", Ct);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        using var json = await Json(response);
        var value = json.RootElement.GetProperty("value").EnumerateArray().ToList();
        value.Should().NotBeEmpty();
        value.Should().AllSatisfy(e => e.GetProperty(Annotation).GetString().Should().StartWith("W/\""));
    }

    [Fact]
    public async Task Etag_survives_select()
    {
        await using var host = await LedgerHost.StartAsync();

        var plain = await host.Client.GetAsync("/odata/Accounts(1)", Ct);
        var selected = await host.Client.GetAsync("/odata/Accounts(1)?$select=Name", Ct);

        selected.StatusCode.Should().Be(HttpStatusCode.OK);
        var expected = ETagOf(plain);
        ETagOf(selected).Should().Be(expected);
        using var json = await Json(selected);
        json.RootElement.TryGetProperty("Version", out _).Should().BeFalse();
        json.RootElement.GetProperty(Annotation).GetString().Should().Be(expected);
    }

    [Fact]
    public async Task Shadow_token_gives_an_etag()
    {
        await using var host = await LedgerHost.StartAsync();

        var one = await host.Client.GetAsync("/odata/Postings(1)", Ct);
        var two = await host.Client.GetAsync("/odata/Postings(2)", Ct);

        one.StatusCode.Should().Be(HttpStatusCode.OK);
        two.StatusCode.Should().Be(HttpStatusCode.OK);
        ETagOf(one).Should().StartWith("W/\"");
        ETagOf(two).Should().StartWith("W/\"");
        ETagOf(one).Should().NotBe(ETagOf(two));
    }

    [Fact]
    public async Task Navigation_reads_carry_etags()
    {
        await using var host = await LedgerHost.StartAsync();

        var postings = await host.Client.GetAsync("/odata/Accounts(1)/Postings", Ct);
        var account = await host.Client.GetAsync("/odata/Postings(1)/Account", Ct);
        var direct = await host.Client.GetAsync("/odata/Accounts(1)", Ct);

        postings.StatusCode.Should().Be(HttpStatusCode.OK);
        using (var json = await Json(postings))
        {
            var value = json.RootElement.GetProperty("value").EnumerateArray().ToList();
            value.Should().HaveCount(2);
            value.Should().AllSatisfy(e => e.GetProperty(Annotation).GetString().Should().StartWith("W/\""));
        }

        account.StatusCode.Should().Be(HttpStatusCode.OK);
        ETagOf(account).Should().Be(ETagOf(direct));
    }

    [Fact]
    public async Task Set_without_concurrency_has_no_etag()
    {
        await using var host = await LedgerHost.StartAsync();

        var response = await host.Client.GetAsync("/odata/Memos(1)", Ct);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        response.Headers.ETag.Should().BeNull();
        using var json = await Json(response);
        json.RootElement.TryGetProperty(Annotation, out _).Should().BeFalse();
    }

    [Fact]
    public async Task Insert_response_carries_the_etag()
    {
        await using var host = await LedgerHost.StartAsync();

        var response = await host.Client.PostAsync("/odata/Accounts", new StringContent("""{"Name":"New","Balance":0}""", Encoding.UTF8, "application/json"), Ct);

        response.StatusCode.Should().Be(HttpStatusCode.Created);
        var header = ETagOf(response);
        header.Should().StartWith("W/\"");
        using var json = await Json(response);
        json.RootElement.GetProperty(Annotation).GetString().Should().Be(header);
    }

    [Fact(Skip = SkipReasons.NeedsDatabaseGeneratedToken, SkipWhen = nameof(TestProviders.IsSqlite), SkipType = typeof(TestProviders))]
    public async Task Database_generated_token_gives_an_etag_that_changes_on_update()
    {
        await using var host = await LedgerHost.StartAsync();
        var first = ETagOf(await host.Client.GetAsync("/odata/Branches(1)", Ct));

        var patched = await PatchAsync(host, "/odata/Branches(1)", """{"Name":"Renamed"}""", first);
        var second = ETagOf(await host.Client.GetAsync("/odata/Branches(1)", Ct));

        patched.StatusCode.Should().BeOneOf(HttpStatusCode.OK, HttpStatusCode.NoContent);
        second.Should().NotBe(first);
    }

    [Fact(Skip = SkipReasons.NeedsDatabaseGeneratedToken, SkipWhen = nameof(TestProviders.IsSqlite), SkipType = typeof(TestProviders))]
    public async Task Stale_database_generated_token_is_412()
    {
        await using var host = await LedgerHost.StartAsync();
        var first = ETagOf(await host.Client.GetAsync("/odata/Branches(1)", Ct));
        (await PatchAsync(host, "/odata/Branches(1)", """{"Name":"Renamed"}""", first)).IsSuccessStatusCode.Should().BeTrue();

        var stale = await PatchAsync(host, "/odata/Branches(1)", """{"Name":"Again"}""", first);

        stale.StatusCode.Should().Be(HttpStatusCode.PreconditionFailed);
    }

    private static async Task<HttpResponseMessage> PatchAsync(LedgerHost host, string url, string json, string ifMatch)
    {
        using var request = new HttpRequestMessage(HttpMethod.Patch, url) { Content = new StringContent(json, Encoding.UTF8, "application/json") };
        request.Headers.TryAddWithoutValidation("If-Match", ifMatch).Should().BeTrue();
        return await host.Client.SendAsync(request, Ct);
    }

    private static string ETagOf(HttpResponseMessage response)
    {
        response.Headers.ETag.Should().NotBeNull("the response should carry an ETag header");
        return response.Headers.ETag!.ToString();
    }

    private static async Task<JsonDocument> Json(HttpResponseMessage response)
        => JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct));
}
