using System.Net;
using System.Text.Json;
using LittleMonkeyGene.OData.Tests.Models;
using LittleMonkeyGene.Testing.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace LittleMonkeyGene.OData.Tests.Http;

public sealed class DeleteTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Delete_answers_204_and_removes_the_row()
    {
        await using var host = await LedgerHost.StartAsync();

        var response = await host.Client.DeleteAsync("/odata/Memos(1)", Ct);

        response.StatusCode.Should().Be(HttpStatusCode.NoContent);
        response.Headers.GetValues("OData-Version").Should().Equal("4.0");
        (await host.InScopeAsync(c => c.Memos.AnyAsync(m => m.Id == 1, Ct))).Should().BeFalse();
    }

    [Fact]
    public async Task Delete_ignores_a_body()
    {
        await using var host = await LedgerHost.StartAsync();
        using var request = new HttpRequestMessage(HttpMethod.Delete, "/odata/Memos(1)")
        {
            Content = new StringContent("""{"Text":"ignored"}""", System.Text.Encoding.UTF8, "application/json"),
        };

        var response = await host.Client.SendAsync(request, Ct);

        response.StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await host.InScopeAsync(c => c.Memos.AnyAsync(m => m.Id == 1, Ct))).Should().BeFalse();
    }

    [Fact]
    public async Task Delete_with_current_etag_succeeds()
    {
        await using var host = await LedgerHost.StartAsync();
        var etag = await ETagOfAsync(host, "/odata/Accounts(1)");

        var response = await SendAsync(host, HttpMethod.Delete, "/odata/Accounts(1)", ifMatch: etag);

        response.StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await AccountExistsAsync(host, 1)).Should().BeFalse();
    }

    [Fact]
    public async Task Delete_with_stale_etag_is_412()
    {
        await using var host = await LedgerHost.StartAsync();
        var etag = await ETagOfAsync(host, "/odata/Accounts(1)");
        await host.InScopeAsync(c => c.Accounts.Where(a => a.Id == 1)
            .ExecuteUpdateAsync(s => s.SetProperty(a => a.Version, Guid.NewGuid()), Ct));

        var response = await SendAsync(host, HttpMethod.Delete, "/odata/Accounts(1)", ifMatch: etag);

        response.StatusCode.Should().Be(HttpStatusCode.PreconditionFailed);
        (await ErrorOf(response)).Code.Should().Be("PreconditionFailed");
        (await AccountExistsAsync(host, 1)).Should().BeTrue();
    }

    [Fact]
    public async Task If_match_star_deletes_without_a_check()
    {
        await using var host = await LedgerHost.StartAsync();

        var response = await SendAsync(host, HttpMethod.Delete, "/odata/Accounts(1)", ifMatch: "*");

        response.StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await AccountExistsAsync(host, 1)).Should().BeFalse();
    }

    [Fact]
    public async Task Missing_key_is_404()
    {
        await using var host = await LedgerHost.StartAsync();

        var response = await host.Client.DeleteAsync("/odata/Memos(99)", Ct);

        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await ErrorOf(response)).Message.Should().Be("There is no Memos with key 99.");
    }

    [Fact]
    public async Task Hidden_row_with_if_match_is_404_like_a_missing_key()
    {
        await using var host = await LedgerHost.StartAsync();

        // A well-formed token of the Accounts set, which the hidden row does not hold.
        var etag = await ETagOfAsync(host, "/odata/Accounts(1)");

        var hidden = await SendAsync(host, HttpMethod.Delete, "/odata/Accounts(2)", ifMatch: etag);
        var missing = await SendAsync(host, HttpMethod.Delete, "/odata/Accounts(99)", ifMatch: etag);

        hidden.StatusCode.Should().Be(HttpStatusCode.NotFound);
        missing.StatusCode.Should().Be(HttpStatusCode.NotFound);
        var hiddenBody = await hidden.Content.ReadAsStringAsync(Ct);
        var missingBody = await missing.Content.ReadAsStringAsync(Ct);
        hiddenBody.Should().Contain("There is no Accounts with key 2.");
        hiddenBody.Replace("key 2.", "key 99.", StringComparison.Ordinal).Should().Be(missingBody);
        (await AccountExistsAsync(host, 2)).Should().BeTrue();
    }

    [Fact]
    public async Task If_match_star_on_a_hidden_or_missing_row_is_412_alike()
    {
        await using var host = await LedgerHost.StartAsync();

        // RFC 9110 §13.1.1: If-Match: * is false when the target has no current representation.
        var hidden = await SendAsync(host, HttpMethod.Delete, "/odata/Accounts(2)", ifMatch: "*");
        var missing = await SendAsync(host, HttpMethod.Delete, "/odata/Accounts(99)", ifMatch: "*");

        hidden.StatusCode.Should().Be(HttpStatusCode.PreconditionFailed);
        missing.StatusCode.Should().Be(HttpStatusCode.PreconditionFailed);
        (await ErrorOf(missing)).Should().Be(("PreconditionFailed", "There is no Accounts with key 99."));
        var hiddenBody = await hidden.Content.ReadAsStringAsync(Ct);
        var missingBody = await missing.Content.ReadAsStringAsync(Ct);
        hiddenBody.Should().Contain("There is no Accounts with key 2.");
        hiddenBody.Replace("key 2.", "key 99.", StringComparison.Ordinal).Should().Be(missingBody);
        (await AccountExistsAsync(host, 2)).Should().BeTrue();
    }

    [Fact]
    public async Task If_match_star_on_a_missing_row_of_a_set_without_etags_is_412()
    {
        await using var host = await LedgerHost.StartAsync();

        var response = await SendAsync(host, HttpMethod.Delete, "/odata/Memos(99)", ifMatch: "*");

        response.StatusCode.Should().Be(HttpStatusCode.PreconditionFailed);
        (await ErrorOf(response)).Should().Be(("PreconditionFailed", "There is no Memos with key 99."));
    }

    [Fact]
    public async Task Composite_key_in_any_order_deletes_the_same_row()
    {
        await using var host = await LedgerHost.StartAsync();

        var response = await host.Client.DeleteAsync("/odata/LineItems(LineNo=2,OrderNo=1)", Ct);

        response.StatusCode.Should().Be(HttpStatusCode.NoContent);
        var texts = await host.InScopeAsync(c => c.LineItems.Select(l => l.Text).ToListAsync(Ct));
        texts.Should().Equal("2-1");
    }

    [Theory]
    [InlineData("W/\"not a token\"", "The If-Match header is not an ETag this service issued.")]
    [InlineData("abc", "The If-Match header is not an ETag this service issued.")]
    [InlineData("\"a\", \"b\"", "The If-Match header must hold one ETag or *.")]
    public async Task Malformed_if_match_is_400(string ifMatch, string message)
    {
        await using var host = await LedgerHost.StartAsync();

        var response = await SendAsync(host, HttpMethod.Delete, "/odata/Accounts(1)", ifMatch: ifMatch);

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await ErrorOf(response)).Message.Should().Be(message);
        (await AccountExistsAsync(host, 1)).Should().BeTrue();
    }

    [Fact]
    public async Task If_match_on_a_set_without_etags_is_400()
    {
        await using var host = await LedgerHost.StartAsync();
        var etag = await ETagOfAsync(host, "/odata/Accounts(1)");

        var response = await SendAsync(host, HttpMethod.Delete, "/odata/Memos(1)", ifMatch: etag);

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await ErrorOf(response)).Message.Should().Be("The entity set 'Memos' has no ETags; If-Match must be * or left out.");
    }

    [Fact]
    public async Task Malformed_if_match_on_a_set_without_etags_names_the_set()
    {
        await using var host = await LedgerHost.StartAsync();

        var response = await SendAsync(host, HttpMethod.Delete, "/odata/Memos(1)", ifMatch: "W/\"not a token\"");

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await ErrorOf(response)).Message.Should().Be("The entity set 'Memos' has no ETags; If-Match must be * or left out.");
    }

    [Fact]
    public async Task If_none_match_is_400()
    {
        await using var host = await LedgerHost.StartAsync();
        using var request = new HttpRequestMessage(HttpMethod.Delete, "/odata/Memos(1)");
        request.Headers.TryAddWithoutValidation("If-None-Match", "*");

        var response = await host.Client.SendAsync(request, Ct);

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await ErrorOf(response)).Message.Should().Be("If-None-Match is not supported.");
    }

    [Fact]
    public async Task Query_option_on_delete_is_400()
    {
        await using var host = await LedgerHost.StartAsync();

        var response = await host.Client.DeleteAsync("/odata/Memos(1)?$select=Text", Ct);

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await ErrorOf(response)).Message.Should().Be("The query option '$select' is not supported on DELETE.");
        (await host.InScopeAsync(c => c.Memos.AnyAsync(m => m.Id == 1, Ct))).Should().BeTrue();
    }

    [Theory]
    [InlineData("DELETE")]
    [InlineData("PATCH")]
    [InlineData("PUT")]
    public async Task Write_methods_on_a_set_are_405(string method)
    {
        await using var host = await LedgerHost.StartAsync();

        var response = await SendAsync(host, new HttpMethod(method), "/odata/Memos");

        response.StatusCode.Should().Be(HttpStatusCode.MethodNotAllowed);
        response.Content.Headers.Allow.Should().Equal("GET", "POST");
        (await ErrorOf(response)).Code.Should().Be("MethodNotAllowed");
    }

    [Fact]
    public async Task Post_on_a_key_is_405()
    {
        await using var host = await LedgerHost.StartAsync();

        var response = await SendAsync(host, HttpMethod.Post, "/odata/Memos(1)");

        response.StatusCode.Should().Be(HttpStatusCode.MethodNotAllowed);
        response.Content.Headers.Allow.Should().Equal("GET", "PATCH", "PUT", "DELETE");
    }

    [Fact]
    public async Task Delete_refused_by_a_foreign_key_is_409()
    {
        await using var host = await LedgerHost.StartAsync();

        var response = await host.Client.DeleteAsync("/odata/Branches(1)", Ct);

        response.StatusCode.Should().Be(HttpStatusCode.Conflict);
        var error = await ErrorOf(response);
        error.Code.Should().Be("Conflict");
        error.Message.Should().Be(
            "The change conflicts with data the database holds, such as a duplicate key or a row that still refers to this one.");
        (await host.InScopeAsync(c => c.Branches.AnyAsync(b => b.Id == 1, Ct))).Should().BeTrue();
    }

    [Theory]
    [InlineData("DELETE", "/odata/Accounts(1)/Postings(1)")]
    [InlineData("DELETE", "/odata/Accounts(1)/Postings")]
    [InlineData("DELETE", "/odata/Accounts(1)/Postings/$count")]
    [InlineData("PATCH", "/odata/Accounts(1)/Postings(1)")]
    [InlineData("PUT", "/odata/Accounts(1)/Postings(1)")]
    public async Task Write_through_a_navigation_is_400(string method, string url)
    {
        await using var host = await LedgerHost.StartAsync();

        var response = await SendAsync(host, new HttpMethod(method), url);

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await ErrorOf(response)).Message.Should().Be(
            "Writes through a navigation are not supported; address the entity through its own entity set.");
        (await host.InScopeAsync(c => c.Postings.CountAsync(Ct))).Should().Be(2);
    }

    [Theory]
    [InlineData("PATCH", "/odata/Accounts(1)/Name")]
    [InlineData("PUT", "/odata/Accounts(1)/Name")]
    [InlineData("DELETE", "/odata/Accounts(1)/Name")]
    public async Task Write_to_a_longer_path_without_a_navigation_is_400(string method, string url)
    {
        await using var host = await LedgerHost.StartAsync();

        var response = await SendAsync(host, new HttpMethod(method), url);

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await ErrorOf(response)).Message.Should().Be("Only an entity set and a key accept PATCH, PUT and DELETE.");
        (await host.InScopeAsync(c => c.Accounts.SingleAsync(a => a.Id == 1, Ct))).Name.Should().Be("First");
    }

    [Fact]
    public async Task Delete_of_another_tenants_product_is_404()
    {
        await using var shop = await ShopFactory.StartAsync();

        // Product 3 belongs to tenant 2.
        var response = await shop.Client().DeleteAsync("/odata/Products(3)", Ct);

        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await ErrorOf(response)).Message.Should().Be("There is no Products with key 3.");
        await using var scope = shop.Services.CreateAsyncScope();
        var context = scope.ServiceProvider.GetRequiredService<LittleMonkeyGene.Samples.Shop.ShopContext>();
        (await context.Products.AsNoTracking().AnyAsync(p => p.Id == 3, Ct)).Should().BeTrue();
    }

    [Fact]
    public async Task Delete_of_another_tenants_supplier_is_404()
    {
        await using var shop = await ShopFactory.StartAsync();

        // Both seeded suppliers belong to tenant 1; the archive wrapper never runs for a row the caller cannot see.
        var response = await shop.Client(tenant: "2").DeleteAsync("/odata/Suppliers('A%2FB')", Ct);

        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await ErrorOf(response)).Message.Should().Be("There is no Suppliers with key A/B.");
        await using var scope = shop.Services.CreateAsyncScope();
        var context = scope.ServiceProvider.GetRequiredService<LittleMonkeyGene.Samples.Shop.ShopContext>();
        (await context.Suppliers.AsNoTracking().SingleAsync(s => s.Code == "A/B", Ct)).Archived.Should().BeFalse();
    }

    private static async Task<HttpResponseMessage> SendAsync(LedgerHost host, HttpMethod method, string url, string? ifMatch = null)
    {
        using var request = new HttpRequestMessage(method, url);
        if (ifMatch is not null)
        {
            // HttpClient refuses a malformed If-Match unless it is added without validation.
            request.Headers.TryAddWithoutValidation("If-Match", ifMatch).Should().BeTrue();
        }

        return await host.Client.SendAsync(request, Ct);
    }

    private static async Task<string> ETagOfAsync(LedgerHost host, string url)
    {
        var response = await host.Client.GetAsync(url, Ct);
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        return response.Headers.ETag!.ToString();
    }

    private static Task<bool> AccountExistsAsync(LedgerHost host, int id)
        => host.InScopeAsync(c => c.Accounts.AnyAsync(a => a.Id == id, Ct));

    private static async Task<(string? Code, string? Message)> ErrorOf(HttpResponseMessage response)
    {
        response.Content.Headers.ContentType!.MediaType.Should().Be("application/json");
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct));
        var error = json.RootElement.GetProperty("error");
        return (error.GetProperty("code").GetString(), error.GetProperty("message").GetString());
    }
}
