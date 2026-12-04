using System.Net;
using System.Security.Claims;
using System.Text.Json;
using LittleMonkeyGene.OData.Tests.Models;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;

namespace LittleMonkeyGene.OData.Tests.Http;

public sealed class SkeletonTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Service_document_lists_every_set()
    {
        await using var host = await ODataTestHost.StartAsync();

        var response = await host.Client.GetAsync("/odata", Ct);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        using var json = await Json(response);
        json.RootElement.GetProperty("value").EnumerateArray().Select(e => e.GetProperty("name").GetString())
            .Should().Equal("Categories", "Products");
        json.RootElement.GetProperty("@odata.context").GetString().Should().EndWith("/odata/$metadata");
    }

    [Fact]
    public async Task Metadata_is_csdl_xml()
    {
        await using var host = await ODataTestHost.StartAsync();

        var response = await host.Client.GetAsync("/odata/$metadata", Ct);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        response.Content.Headers.ContentType!.MediaType.Should().Be("application/xml");
        (await response.Content.ReadAsStringAsync(Ct)).Should().Contain("<EntitySet Name=\"Products\"");
    }

    [Fact]
    public async Task Unknown_set_is_404_with_odata_error()
    {
        await using var host = await ODataTestHost.StartAsync();

        var response = await host.Client.GetAsync("/odata/Nope", Ct);

        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await ErrorOf(response)).Code.Should().NotBeNullOrEmpty();
    }

    [Theory]
    [InlineData("/odata/Products(1)/Name", "Name")]
    [InlineData("/odata/Products/$ref", "$ref")]
    [InlineData("/odata/Products(1)/Name/$value", "Name")]
    public async Task Unsupported_segment_is_400_naming_it(string url, string segment)
    {
        await using var host = await ODataTestHost.StartAsync();

        var response = await host.Client.GetAsync(url, Ct);

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await ErrorOf(response)).Message.Should().Contain(segment);
    }

    [Fact]
    public async Task Url_over_the_limit_is_400()
    {
        await using var host = await ODataTestHost.StartAsync();
        var filter = "Name eq '" + new string('a', 5000) + "'";

        var response = await host.Client.GetAsync("/odata/Products?$filter=" + Uri.EscapeDataString(filter), Ct);

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await ErrorOf(response)).Message.Should().Contain("4096");
    }

    [Fact]
    public async Task Filter_over_the_depth_limit_is_400()
    {
        await using var host = await ODataTestHost.StartAsync();
        var filter = new string('(', 40) + "Id eq 1" + new string(')', 40);

        var response = await host.Client.GetAsync("/odata/Products?$filter=" + Uri.EscapeDataString(filter), Ct);

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await ErrorOf(response)).Message.Should().Contain("nested deeper than 32 levels");
    }

    [Theory]
    [InlineData(32, HttpStatusCode.OK)]
    [InlineData(33, HttpStatusCode.BadRequest)]
    public async Task Filter_depth_limit_boundary(int levels, HttpStatusCode status)
    {
        await using var host = await ODataTestHost.StartAsync();
        var filter = new string('(', levels) + "Id eq 1" + new string(')', levels);

        var response = await host.Client.GetAsync("/odata/Products?$filter=" + Uri.EscapeDataString(filter), Ct);

        // 32 levels get past the parser and are read; 33 are refused by the depth check.
        response.StatusCode.Should().Be(status);
        if (status == HttpStatusCode.BadRequest)
        {
            (await ErrorOf(response)).Message.Should().Contain("nested deeper than 32 levels");
        }
    }

    [Fact]
    public async Task Filter_within_the_depth_limit_is_parsed()
    {
        await using var host = await ODataTestHost.StartAsync();
        var filter = new string('(', 5) + "Id eq 1" + new string(')', 5);

        var response = await host.Client.GetAsync("/odata/Products?$filter=" + Uri.EscapeDataString(filter), Ct);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task Navigation_missing_from_the_api_model_is_left_out_with_a_warning()
    {
        // The host's API model registers the entities but none of their navigations, which the guard would refuse.
        await using var host = await ODataTestHost.StartAsync();

        var metadata = await host.Client.GetStringAsync("/odata/$metadata", Ct);
        var navigation = await host.Client.GetAsync("/odata/Categories(1)/Products", Ct);

        metadata.Should().NotContain("NavigationProperty");
        navigation.StatusCode.Should().Be(HttpStatusCode.NotFound);
        host.Logs.Entries.Where(e => e.Level == LogLevel.Warning).Select(e => e.Message).Should().Contain(
            [
                "OData model: Navigation 'Products' of entity type Category is not registered in the API model; it is left out.",
                "OData model: Navigation 'Category' of entity type Product is not registered in the API model; it is left out.",
            ]);
    }

    [Fact]
    public async Task Navigation_registered_in_the_api_model_is_in_the_metadata()
    {
        await using var host = await ODataTestHost.StartAsync(
            model: m => m.Collection<Category, Product>("Products", c => c.Products).Reference<Product, Category>("Category", p => p.Category));

        var metadata = await host.Client.GetStringAsync("/odata/$metadata", Ct);

        metadata.Should().Contain("<NavigationProperty Name=\"Products\"").And.Contain("<NavigationProperty Name=\"Category\"");
        host.Logs.Entries.Should().NotContain(e => e.Message.Contains("not registered in the API model"));
    }

    [Theory]
    [InlineData("GET", "/odata/Products/$count")]
    [InlineData("POST", "/odata/Products")]
    public async Task Counting_and_inserting_are_refused_until_their_handlers_arrive(string method, string url)
    {
        await using var host = await ODataTestHost.StartAsync();

        var response = await host.Client.SendAsync(new HttpRequestMessage(new HttpMethod(method), url), Ct);

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await ErrorOf(response)).Message.Should().Contain("not supported yet");
    }

    [Fact]
    public async Task Post_outside_an_entity_set_is_400()
    {
        await using var host = await ODataTestHost.StartAsync();

        var response = await host.Client.PostAsync("/odata/Products(1)", new StringContent("{}"), Ct);

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await ErrorOf(response)).Message.Should().Contain("GET only");
    }

    [Fact]
    public async Task Malformed_filter_is_400_with_the_parser_message()
    {
        await using var host = await ODataTestHost.StartAsync();

        var response = await host.Client.GetAsync("/odata/Products?$filter=" + Uri.EscapeDataString("Id eq"), Ct);

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await ErrorOf(response)).Message.Should().NotContain("nested deeper");
    }

    [Fact]
    public async Task Invalid_options_are_refused_when_mapping()
    {
        var act = async () => await ODataTestHost.StartAsync(configure: o => o.PageSize = 0);

        await act.Should().ThrowAsync<ArgumentOutOfRangeException>();
    }

    [Fact]
    public async Task Missing_required_caller_value_is_500_and_logged()
    {
        await using var host = await ODataTestHost.StartAsync(model: m => m.CallerContext<Tenant, TenantContext>());

        var response = await host.Client.GetAsync("/odata/Products", Ct);

        response.StatusCode.Should().Be(HttpStatusCode.InternalServerError);
        (await ErrorOf(response)).Message.Should().NotContain(nameof(TenantContext), "server detail stays in the log");
        host.Logs.Entries.Should().Contain(e => e.Level == LogLevel.Error && e.Exception is InvalidOperationException);
    }

    [Fact]
    public async Task Callback_values_reach_caller_context_classes()
    {
        await using var host = await ODataTestHost.StartAsync(
            model: m => m.CallerContext<Tenant, TenantContext>(),
            values: v => v.Add(new Tenant(2)));

        await host.Client.GetAsync("/odata/Products", Ct);

        host.LastTenant.Should().Be(2);
    }

    [Fact]
    public async Task Callback_cannot_change_the_user()
    {
        var forged = new ClaimsPrincipal(new ClaimsIdentity([new Claim("sub", "admin")], "forged"));
        await using var host = await ODataTestHost.StartAsync(
            model: m => m.CallerContext<ClaimsPrincipal, UserContext>(),
            values: v => v.Http.User = forged);

        await host.Client.GetAsync("/odata/Products", Ct);

        host.LastUser.Should().NotBeNull();
        host.LastUser.Should().NotBeSameAs(forged);
        host.LastUser!.Identity!.IsAuthenticated.Should().BeFalse();
    }

    [Fact]
    public void Callback_cannot_pass_a_principal()
    {
        var values = new ODataCallerValues(new DefaultHttpContext());

        var act = () => values.Add(new ClaimsPrincipal());

        act.Should().Throw<InvalidOperationException>();
    }

    [Fact]
    public void Callback_cannot_pass_two_values_of_one_type()
    {
        var values = new ODataCallerValues(new DefaultHttpContext()).Add(new Tenant(1));

        var act = () => values.Add(new Tenant(2));

        act.Should().Throw<InvalidOperationException>();
        values.Values.Should().Equal((typeof(Tenant), (object)new Tenant(1)));
    }

    [Fact]
    public async Task MapOData_returns_a_group_that_accepts_authorization()
    {
        await using var host = await ODataTestHost.StartAsync(requireAuthorization: true);

        var response = await host.Client.GetAsync("/odata/$metadata", Ct);

        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task Metadata_rejects_post()
    {
        await using var host = await ODataTestHost.StartAsync();

        var response = await host.Client.PostAsync("/odata/$metadata", new StringContent("{}"), Ct);

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await ErrorOf(response)).Message.Should().Contain("$metadata");
    }

    private static async Task<JsonDocument> Json(HttpResponseMessage response)
        => await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(Ct), cancellationToken: Ct);

    private static async Task<(string? Code, string? Message)> ErrorOf(HttpResponseMessage response)
    {
        response.Content.Headers.ContentType!.MediaType.Should().Be("application/json");
        using var json = await Json(response);
        var error = json.RootElement.GetProperty("error");
        return (error.GetProperty("code").GetString(), error.GetProperty("message").GetString());
    }
}
