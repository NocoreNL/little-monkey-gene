using System.Security.Claims;
using System.Text.Json;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

namespace LittleMonkeyGene.OData.Tests.Http;

public sealed class ODataErrorsTests
{
    [Theory]
    [InlineData(ProblemKind.Forbidden, 403)]
    [InlineData(ProblemKind.NotFound, 404)]
    [InlineData(ProblemKind.Invalid, 400)]
    [InlineData(ProblemKind.Conflict, 409)]
    [InlineData(ProblemKind.PreconditionFailed, 412)]
    public async Task Problem_kind_sets_the_status(ProblemKind kind, int status)
    {
        var http = Context(authenticated: true);

        await ODataErrors.WriteProblemAsync(http, new Problem(kind, "No."));

        http.Response.StatusCode.Should().Be(status);
        using var json = Body(http);
        json.RootElement.GetProperty("error").GetProperty("message").GetString().Should().Be("No.");
    }

    [Fact]
    public async Task Precondition_failed_has_its_code()
    {
        var http = Context(authenticated: true);

        await ODataErrors.WriteProblemAsync(http, new Problem(ProblemKind.PreconditionFailed, "Changed."));

        using var json = Body(http);
        json.RootElement.GetProperty("error").GetProperty("code").GetString().Should().Be("PreconditionFailed");
    }

    [Fact]
    public async Task Problem_details_become_error_details()
    {
        var http = Context(authenticated: true);
        var details = new Dictionary<string, string[]> { ["Name"] = ["Too long.", "Taken."] };

        await ODataErrors.WriteProblemAsync(http, new Problem(ProblemKind.Invalid, "Invalid.", details));

        using var json = Body(http);
        json.RootElement.GetProperty("error").GetProperty("details").EnumerateArray()
            .Select(d => (d.GetProperty("target").GetString(), d.GetProperty("message").GetString()))
            .Should().Equal(("Name", "Too long."), ("Name", "Taken."));
    }

    [Fact]
    public async Task Forbidden_for_an_anonymous_user_challenges()
    {
        var http = Context(authenticated: false, challenge: true);

        await ODataErrors.WriteProblemAsync(http, new Problem(ProblemKind.Forbidden, "No."));

        http.Response.StatusCode.Should().Be(401);
    }

    [Fact]
    public async Task Forbidden_for_an_anonymous_user_without_a_scheme_is_403()
    {
        var http = Context(authenticated: false);

        await ODataErrors.WriteProblemAsync(http, new Problem(ProblemKind.Forbidden, "No."));

        http.Response.StatusCode.Should().Be(403);
    }

    [Fact]
    public async Task Messages_refuse_synchronous_streams()
    {
        var http = Context(authenticated: false);
        var response = new ODataHttpResponseMessage(http.Response);
        var request = new ODataHttpRequestMessage(http.Request);

        ((Action)(() => response.GetStream())).Should().Throw<NotSupportedException>();
        ((Action)(() => request.GetStream())).Should().Throw<NotSupportedException>();
        (await response.GetStreamAsync(TestContext.Current.CancellationToken)).Should().BeSameAs(http.Response.Body);
        (await request.GetStreamAsync(TestContext.Current.CancellationToken)).Should().BeSameAs(http.Request.Body);
    }

    [Fact]
    public void Response_message_maps_headers_and_status()
    {
        var http = Context(authenticated: false);
        var response = new ODataHttpResponseMessage(http.Response) { StatusCode = 201 };

        response.SetHeader("OData-Version", "4.0");

        http.Response.StatusCode.Should().Be(201);
        response.GetHeader("OData-Version").Should().Be("4.0");
        response.Headers.Should().Contain(KeyValuePair.Create("OData-Version", "4.0"));
        response.SetHeader("OData-Version", null!);
        response.GetHeader("OData-Version").Should().BeNull();
    }

    [Fact]
    public void Request_message_reads_the_request()
    {
        var http = Context(authenticated: false);
        http.Request.Method = "POST";
        http.Request.Scheme = "http";
        http.Request.Host = new HostString("localhost");
        http.Request.Path = "/odata/Products";
        http.Request.Headers.ContentType = "application/json";
        var request = new ODataHttpRequestMessage(http.Request);

        request.Method.Should().Be("POST");
        request.Url.Should().Be(new Uri("http://localhost/odata/Products"));
        request.GetHeader("Content-Type").Should().Be("application/json");
        request.Headers.Should().Contain(KeyValuePair.Create("Content-Type", "application/json"));
        ((Action)(() => request.SetHeader("X", "y"))).Should().Throw<NotSupportedException>();
    }

    private static DefaultHttpContext Context(bool authenticated, bool challenge = false)
    {
        var services = new ServiceCollection().AddLogging();
        if (challenge)
        {
            services.AddAuthentication("Test").AddScheme<AuthenticationSchemeOptions, ChallengeOnlyHandler>("Test", null);
        }

        return new DefaultHttpContext
        {
            RequestServices = services.BuildServiceProvider(),
            User = authenticated ? new ClaimsPrincipal(new ClaimsIdentity([], "test")) : new ClaimsPrincipal(new ClaimsIdentity()),
            Response = { Body = new MemoryStream() },
        };
    }

    private static JsonDocument Body(HttpContext http)
    {
        http.Response.Body.Position = 0;
        return JsonDocument.Parse(http.Response.Body);
    }

    private sealed class ChallengeOnlyHandler(
        Microsoft.Extensions.Options.IOptionsMonitor<AuthenticationSchemeOptions> options,
        Microsoft.Extensions.Logging.ILoggerFactory logger,
        System.Text.Encodings.Web.UrlEncoder encoder)
        : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
    {
        protected override Task<AuthenticateResult> HandleAuthenticateAsync() => Task.FromResult(AuthenticateResult.NoResult());
    }
}
