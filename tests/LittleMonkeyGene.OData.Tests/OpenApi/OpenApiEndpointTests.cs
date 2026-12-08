using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using LittleMonkeyGene.OData.Tests.Http;
using LittleMonkeyGene.OData.Tests.Models;
using Microsoft.Extensions.Logging;
using Microsoft.OpenApi;

namespace LittleMonkeyGene.OData.Tests.OpenApi;

/// <summary>
/// The OpenAPI document served at <c>$openapi</c>.
/// </summary>
public sealed class OpenApiEndpointTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Openapi_is_served_as_3_1_json()
    {
        await using var shop = await ShopFactory.StartAsync();
        using var client = shop.Client();

        using var response = await client.GetAsync("/odata/$openapi", Ct);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        response.Content.Headers.ContentType!.MediaType.Should().Be("application/json");
        var document = await DocumentAsync(response);
        document["openapi"]!.GetValue<string>().Should().StartWith("3.1");
        document["servers"]![0]!["url"]!.GetValue<string>().Should().Be("/odata/");
        document["paths"]!.AsObject().Should().ContainKey("/Products");
    }

    [Fact]
    public async Task Version_3_0_is_served()
    {
        await using var shop = await ShopFactory.StartAsync();
        using var client = shop.Client();

        using var v30 = await client.GetAsync("/odata/$openapi?version=3.0", Ct);
        using var v31 = await client.GetAsync("/odata/$openapi?version=3.1", Ct);

        v30.StatusCode.Should().Be(HttpStatusCode.OK);
        (await DocumentAsync(v30))["openapi"]!.GetValue<string>().Should().StartWith("3.0");
        v31.StatusCode.Should().Be(HttpStatusCode.OK);
        (await DocumentAsync(v31))["openapi"]!.GetValue<string>().Should().StartWith("3.1");
    }

    [Theory]
    [InlineData("2.0", "2.0")]
    [InlineData("3", "3")]
    [InlineData("", "")]
    [InlineData("3.0&version=3.1", "3.0,3.1")]
    public async Task Unknown_version_is_400(string query, string named)
    {
        await using var shop = await ShopFactory.StartAsync();
        using var client = shop.Client();

        using var response = await client.GetAsync("/odata/$openapi?version=" + query, Ct);

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await MessageAsync(response)).Should().Be($"The OpenAPI version '{named}' is not supported; use 3.1 or 3.0.");
    }

    [Theory]
    [InlineData("POST")]
    [InlineData("PATCH")]
    [InlineData("PUT")]
    [InlineData("DELETE")]
    public async Task Post_is_405_with_Allow_GET(string method)
    {
        await using var shop = await ShopFactory.StartAsync();
        using var client = shop.Client();
        using var request = new HttpRequestMessage(new HttpMethod(method), "/odata/$openapi");

        using var response = await client.SendAsync(request, Ct);

        response.StatusCode.Should().Be(HttpStatusCode.MethodNotAllowed);
        response.Content.Headers.Allow.Should().Equal("GET");
    }

    [Fact]
    public async Task Disabled_is_404()
    {
        await using var host = await ODataTestHost.StartAsync(configure: o => o.OpenApiEnabled = false);

        using var response = await host.Client.GetAsync("/odata/$openapi", Ct);

        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await MessageAsync(response)).Should().Be("Resource not found for the segment '$openapi'.");
    }

    [Fact]
    public async Task Hook_runs_once_and_its_changes_appear()
    {
        var calls = 0;
        await using var host = await ODataTestHost.StartAsync(configure: o => o.ConfigureOpenApi = d =>
        {
            Interlocked.Increment(ref calls);
            d.Info.Title = "Shop API";
        });

        var first = await DocumentAsync(await host.Client.GetAsync("/odata/$openapi", Ct));
        var second = await DocumentAsync(await host.Client.GetAsync("/odata/$openapi", Ct));

        first["info"]!["title"]!.GetValue<string>().Should().Be("Shop API");
        second["info"]!["title"]!.GetValue<string>().Should().Be("Shop API");
        calls.Should().Be(1);

        // Once per version.
        var v30 = await DocumentAsync(await host.Client.GetAsync("/odata/$openapi?version=3.0", Ct));
        v30["info"]!["title"]!.GetValue<string>().Should().Be("Shop API");
        calls.Should().Be(2);
    }

    [Fact]
    public async Task Hook_failure_is_500_and_retried()
    {
        var calls = 0;
        await using var host = await ODataTestHost.StartAsync(configure: o => o.ConfigureOpenApi = d =>
        {
            if (Interlocked.Increment(ref calls) <= 2)
            {
                throw new InvalidOperationException("The host's hook failed.");
            }

            d.Info.Title = "Recovered";
        });

        using var first = await host.Client.GetAsync("/odata/$openapi", Ct);
        using var second = await host.Client.GetAsync("/odata/$openapi", Ct);
        using var third = await host.Client.GetAsync("/odata/$openapi", Ct);

        first.StatusCode.Should().Be(HttpStatusCode.InternalServerError);
        (await MessageAsync(first)).Should().Be("The server could not process the request.");
        second.StatusCode.Should().Be(HttpStatusCode.InternalServerError);
        third.StatusCode.Should().Be(HttpStatusCode.OK);
        (await DocumentAsync(third))["info"]!["title"]!.GetValue<string>().Should().Be("Recovered");
        calls.Should().Be(3);
        var failures = host.Logs.Entries.Where(e => e.EventId.Id == 106).ToList();
        failures.Should().HaveCount(2).And.AllSatisfy(e =>
        {
            e.Level.Should().Be(LogLevel.Error);
            e.Message.Should().Be("The OpenAPI document of odata could not be built.");
            e.Exception.Should().BeOfType<InvalidOperationException>().Which.Message.Should().Be("The host's hook failed.");
        });
        host.Logs.Entries.Should().NotContain(e => e.EventId.Id == 101);
    }

    [Fact]
    public async Task Prefix_with_segments_is_in_the_server_url()
    {
        await using var host = await ODataTestHost.StartAsync(prefix: "api/v1/odata");

        using var response = await host.Client.GetAsync("/api/v1/odata/$openapi", Ct);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var document = await DocumentAsync(response);
        document["servers"]![0]!["url"]!.GetValue<string>().Should().Be("/api/v1/odata/");
        document["paths"]!.AsObject().Select(p => p.Key).Should().Contain(["/Products", "/Products({Id})", "/Categories"])
            .And.AllSatisfy(p => p.Should().NotContain("odata"));
    }

    [Fact]
    public async Task Endpoints_have_their_own_server_url_and_hook()
    {
        await using var host = await ODataTestHost.StartAsync(
            configure: o => o.ConfigureOpenApi = d => d.Info.Title = "First",
            endpoints: app => app.MapOData<ShopContext>("second", configure: o => o.ConfigureOpenApi = d => d.Info.Title = "Second"));

        var first = await DocumentAsync(await host.Client.GetAsync("/odata/$openapi", Ct));
        var second = await DocumentAsync(await host.Client.GetAsync("/second/$openapi", Ct));
        var firstAgain = await DocumentAsync(await host.Client.GetAsync("/odata/$openapi", Ct));

        first["servers"]![0]!["url"]!.GetValue<string>().Should().Be("/odata/");
        first["info"]!["title"]!.GetValue<string>().Should().Be("First");
        second["servers"]![0]!["url"]!.GetValue<string>().Should().Be("/second/");
        second["info"]!["title"]!.GetValue<string>().Should().Be("Second");
        firstAgain["info"]!["title"]!.GetValue<string>().Should().Be("First");
    }

    [Fact]
    public async Task The_server_url_ignores_the_host()
    {
        await using var host = await ODataTestHost.StartAsync();
        using var spoofed = new HttpRequestMessage(HttpMethod.Get, "/ODATA/$openapi");
        spoofed.Headers.Host = "evil.example";

        // The first request, which builds the document, names another host and other casing.
        using var firstResponse = await host.Client.SendAsync(spoofed, Ct);
        var firstText = await firstResponse.Content.ReadAsStringAsync(Ct);
        var first = await DocumentAsync(firstResponse);
        var second = await DocumentAsync(await host.Client.GetAsync("/odata/$openapi", Ct));

        first["servers"]![0]!["url"]!.GetValue<string>().Should().Be("/odata/");
        second["servers"]![0]!["url"]!.GetValue<string>().Should().Be("/odata/");
        firstText.Should().NotContain("evil.example").And.NotContain("localhost").And.NotContain("http://");
    }

    [Fact]
    public async Task The_server_url_has_the_path_base()
    {
        await using var host = await ODataTestHost.StartAsync(prefix: "api/v1/odata", pathBase: "/shop");

        using var response = await host.Client.GetAsync("/shop/api/v1/odata/$openapi", Ct);

        (await DocumentAsync(response))["servers"]![0]!["url"]!.GetValue<string>().Should().Be("/shop/api/v1/odata/");
    }

    [Fact]
    public async Task Openapi_needs_no_caller_values()
    {
        // The sample's tenant is a required caller context: a data request without the header fails, the document does not.
        await using var shop = await ShopFactory.StartAsync();
        using var client = shop.Client(tenant: null);

        using var products = await client.GetAsync("/odata/Products", Ct);
        using var response = await client.GetAsync("/odata/$openapi", Ct);

        products.IsSuccessStatusCode.Should().BeFalse();
        response.StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Theory]
    [InlineData("/odata/$openapi/x", HttpStatusCode.NotFound, "Resource not found for the segment '$openapi'.")]
    [InlineData("/odata/Products/$openapi", HttpStatusCode.BadRequest, "The request URI is not valid. Since the segment 'Products' refers to a collection")]
    public async Task Only_the_whole_path_is_the_document(string path, HttpStatusCode status, string message)
    {
        await using var shop = await ShopFactory.StartAsync();
        using var client = shop.Client();

        using var response = await client.GetAsync(path, Ct);

        // ODataLib's answer, as before $openapi was served.
        response.StatusCode.Should().Be(status);
        (await MessageAsync(response)).Should().StartWith(message);
    }

    [Fact]
    public async Task Collection_responses_describe_the_next_link()
    {
        await using var shop = await ShopFactory.StartAsync();
        using var client = shop.Client();

        using var response = await client.GetAsync("/odata/$openapi", Ct);

        // The service pages collections; the response of GET /Products refers to a schema that has @odata.nextLink.
        var document = await DocumentAsync(response);
        var schema = document["paths"]!["/Products"]!["get"]!["responses"]!["200"]!;
        Resolve(document, schema).Should().Contain(s => s.AsObject().ContainsKey("properties") && s["properties"]!.AsObject().ContainsKey("@odata.nextLink"));
    }

    [Theory]
    [InlineData("3.0")]
    [InlineData("3.1")]
    public async Task Sample_hook_describes_its_headers_and_the_document_validates(string version)
    {
        await using var shop = await ShopFactory.StartAsync();
        using var client = shop.Client();

        using var response = await client.GetAsync("/odata/$openapi?version=" + version, Ct);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var json = await response.Content.ReadAsStringAsync(Ct);
        var (parsed, diagnostic) = OpenApiDocument.Parse(json, "json");
        parsed.Should().NotBeNull();
        diagnostic!.SpecificationVersion.Should().Be(version == "3.0" ? OpenApiSpecVersion.OpenApi3_0 : OpenApiSpecVersion.OpenApi3_1);
        diagnostic.Errors.Should().BeEmpty();
        diagnostic.Warnings.Should().BeEmpty();

        var document = JsonNode.Parse(json)!;
        document["info"]!["title"]!.GetValue<string>().Should().Be("Shop sample");
        document["info"]!["version"]!.GetValue<string>().Should().Be("1.0");

        var scheme = document["components"]!["securitySchemes"]!["X-User"]!;
        scheme["type"]!.GetValue<string>().Should().Be("apiKey");
        scheme["in"]!.GetValue<string>().Should().Be("header");
        scheme["name"]!.GetValue<string>().Should().Be("X-User");
        document["security"]!.AsArray().Should().ContainSingle()
            .Which!.AsObject().Select(r => r.Key).Should().Equal("X-User");

        var tenant = document["components"]!["parameters"]!["X-Tenant"]!;
        tenant["in"]!.GetValue<string>().Should().Be("header");
        tenant["required"]!.GetValue<bool>().Should().BeTrue();
        var operations = document["paths"]!.AsObject()
            .SelectMany(p => p.Value!.AsObject().Where(m => m.Key is "get" or "post" or "patch" or "put" or "delete").Select(m => (Path: p.Key, Method: m.Key, Operation: m.Value!)))
            .ToList();
        operations.Should().HaveCountGreaterThan(20).And.AllSatisfy(o => o.Operation["parameters"]!.AsArray()
            .Select(p => p!["$ref"]?.GetValue<string>())
            .Should().ContainSingle(r => r == "#/components/parameters/X-Tenant", $"{o.Method} {o.Path}"));
    }

    private static IEnumerable<JsonNode> Resolve(JsonNode document, JsonNode node)
    {
        // Follows $ref, allOf, content and schema until the schemas that hold properties.
        var seen = new HashSet<JsonNode>(ReferenceEqualityComparer.Instance);
        var queue = new Queue<JsonNode>([node]);
        while (queue.TryDequeue(out var current))
        {
            if (!seen.Add(current) || current is not JsonObject o)
            {
                continue;
            }

            yield return current;
            if (o["$ref"]?.GetValue<string>() is { } reference)
            {
                var target = reference.TrimStart('#', '/').Split('/').Aggregate((JsonNode?)document, (n, part) => n?[part.Replace("~1", "/", StringComparison.Ordinal)]);
                if (target is not null)
                {
                    queue.Enqueue(target);
                }
            }

            foreach (var key in new[] { "allOf", "anyOf", "content", "schema", "application/json" })
            {
                switch (o[key])
                {
                    case JsonArray array:
                        foreach (var item in array.OfType<JsonNode>())
                        {
                            queue.Enqueue(item);
                        }

                        break;
                    case JsonObject child:
                        queue.Enqueue(child);
                        break;
                }
            }
        }
    }

    private static async Task<JsonNode> DocumentAsync(HttpResponseMessage response)
    {
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        return JsonNode.Parse(await response.Content.ReadAsStringAsync(Ct))!;
    }

    private static async Task<string?> MessageAsync(HttpResponseMessage response)
    {
        using var json = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(Ct), cancellationToken: Ct);
        return json.RootElement.GetProperty("error").GetProperty("message").GetString();
    }
}
