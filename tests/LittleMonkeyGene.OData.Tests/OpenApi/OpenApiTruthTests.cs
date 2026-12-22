using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Xml;
using LittleMonkeyGene.OData.Tests.Http;
using LittleMonkeyGene.Testing.Hosting;
using Microsoft.OData.Edm;
using Microsoft.OData.Edm.Csdl;

namespace LittleMonkeyGene.OData.Tests.OpenApi;

/// <summary>
/// The sample's OpenAPI document against the service: every path, method and query option it lists is walked and
/// requested, and none may be answered as something the service does not support. The document is read, not a list
/// of what it should hold, so a new set or operation is covered as soon as the document lists it.
/// </summary>
public sealed class OpenApiTruthTests
{
    // What the adapter answers when it does not serve a path, a method or a query option at all. Refusals of the
    // caller, the value or the entity (403, 404 for a missing entity, 412, 422, a 400 that names a bad value) are fine.
    private static readonly string[] NotServed =
    [
        "is not supported",
        "are not supported",
        "does not apply to $count",
        "applies to collections only",
        "apply to collections",
        "cannot be applied to the result of",
        "cannot be expanded",
        "cannot be created over OData",
        "cannot be read in an expansion",
        "Only an entity set and a key accept",
        "navigates from a collection",
        "Resource not found for the segment",
        "Nothing can follow the operation",
        "$orderby: only a property, or a property of a single-valued navigation, is supported.",
    ];

    private static readonly string[] RefusedOptions = ["$search", "$apply", "$compute", "$levels"];

    private static readonly string[] Methods = ["get", "put", "post", "delete", "options", "head", "patch", "trace"];

    public static TheoryData<string> Versions => ["3.1", "3.0"];

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Theory]
    [MemberData(nameof(Versions))]
    public async Task Advertised_options_are_served(string version)
    {
        await using var shop = await ShopFactory.StartAsync();
        using var client = shop.Client();
        var document = await DocumentAsync(client, version);
        var walker = new PathResolver(client, await ModelAsync(client), document);
        var requested = 0;

        foreach (var (path, item) in document["paths"]!.AsObject())
        {
            if (item!["get"] is not JsonObject get)
            {
                continue;
            }

            var (url, type) = await walker.ResolveAsync(path, Parameters(document, item, get));
            var options = Parameters(document, item, get)
                .Where(p => p["in"]!.GetValue<string>() == "query")
                .Select(p => p["name"]!.GetValue<string>())
                .ToList();

            await ExpectSuccessAsync(client, url, $"GET {path}");
            requested++;
            foreach (var option in options)
            {
                var values = Values(option, type, path).ToList();
                values.Should().NotBeEmpty($"{path} lists {option}, so a value of it must be requestable");
                foreach (var value in values)
                {
                    await ExpectSuccessAsync(client, $"{url}?{option}={Uri.EscapeDataString(value)}", $"GET {path}?{option}={value}");
                    requested++;
                }
            }
        }

        requested.Should().BeGreaterThan(20);
    }

    [Theory]
    [MemberData(nameof(Versions))]
    public async Task Advertised_methods_are_served(string version)
    {
        await using var shop = await ShopFactory.StartAsync();
        using var client = shop.Client();
        var document = await DocumentAsync(client, version);
        var walker = new PathResolver(client, await ModelAsync(client), document);

        // Inserts first, so that the update and delete of a set's entity use the entity just inserted where there is one;
        // then updates, then actions, and deletes last.
        var operations = document["paths"]!.AsObject()
            .SelectMany(p => p.Value!.AsObject()
                .Where(m => m.Key is "post" or "patch" or "put" or "delete" or "options" or "head" or "trace")
                .Select(m => (Path: p.Key, Item: p.Value!, Method: m.Key, Operation: (JsonObject)m.Value!)))
            .OrderBy(o => o.Method switch
            {
                "post" when !IsOperation(o.Operation) => 0,
                "patch" or "put" => 1,
                "post" => 2,
                _ => 3,
            })
            .ToList();
        operations.Should().NotBeEmpty();

        // Each write must be handled, not only not refused as unsupported: an authorizer or validator that refused every
        // request would otherwise let the test pass.
        var handled = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var (path, item, method, operation) in operations)
        {
            var parameters = Parameters(document, item, operation);
            var (url, _) = await walker.ResolveAsync(path, parameters, preferInserted: method != "post");
            var body = operation["requestBody"] is { } requestBody
                ? await BodyAsync(client, document, walker, requestBody, method, url)
                : null;
            using var response = await ExpectServedAsync(client, new HttpMethod(method.ToUpperInvariant()), url, body, $"{method.ToUpperInvariant()} {path}");
            if (response.IsSuccessStatusCode)
            {
                handled[method] = handled.GetValueOrDefault(method) + 1;
            }

            if (method == "post" && !IsOperation(operation))
            {
                response.StatusCode.Should().Be(HttpStatusCode.Created, $"POST {path} inserts into a set: {await response.Content.ReadAsStringAsync(Ct)}");
                walker.Inserted(path, JsonNode.Parse(await response.Content.ReadAsStringAsync(Ct))!.AsObject());
            }
        }

        foreach (var method in operations.Select(o => o.Method).Distinct())
        {
            handled.GetValueOrDefault(method).Should().BeGreaterThan(0, $"the document lists {method.ToUpperInvariant()} operations, so at least one must succeed");
        }
    }

    [Theory]
    [MemberData(nameof(Versions))]
    public async Task Refused_options_are_not_advertised(string version)
    {
        await using var shop = await ShopFactory.StartAsync();
        using var client = shop.Client();
        var document = await DocumentAsync(client, version);
        var paths = document["paths"]!.AsObject();

        var parameters = paths
            .SelectMany(p => p.Value!.AsObject())
            .Where(m => m.Key == "parameters" || Methods.Contains(m.Key))
            .SelectMany(m => m.Key == "parameters" ? m.Value!.AsArray() : m.Value!["parameters"]?.AsArray() ?? [])
            .Select(p => Dereference(document, p!)["name"]!.GetValue<string>())
            .Concat(document["components"]?["parameters"]?.AsObject().Select(p => p.Value!["name"]!.GetValue<string>()) ?? [])
            .ToList();
        parameters.Should().NotBeEmpty().And.NotContain(n => RefusedOptions.Contains(n, StringComparer.OrdinalIgnoreCase));
        var text = document.ToJsonString();
        text.Should().NotContain("$levels").And.NotContain("$apply").And.NotContain("$compute").And.NotContain("$search");

        // A path that goes past a set and a key is a navigation, a $count or an operation: none takes PATCH, PUT or
        // DELETE, and only an action takes POST.
        foreach (var (path, item) in paths)
        {
            var segments = path.Split('/', StringSplitOptions.RemoveEmptyEntries);
            var methods = item!.AsObject().Select(m => m.Key).Where(Methods.Contains).ToList();
            if (segments.Length > 1)
            {
                methods.Should().NotContain(["patch", "put", "delete"], $"{path} goes through a navigation or an operation");
                if (methods.Contains("post"))
                {
                    IsOperation(item["post"]!.AsObject()).Should().BeTrue($"{path} takes POST, so it must be an action");
                }
            }

            segments.Should().NotContain("$ref", $"{path} is a reference path, which the service refuses");
        }

        // Nested entities in a body are refused ("deep insert and @odata.bind are not supported"), so every navigation
        // property of a body's schema is read-only. The navigations come from the model, not from the converter's
        // x-ms-navigationProperty tag, so that one the converter writes as a bare reference is covered too.
        var model = await ModelAsync(client);
        var navigations = model.SchemaElements.OfType<IEdmEntityType>()
            .SelectMany(t => t.DeclaredNavigationProperties().Select(n => (Type: t.FullName(), n.Name)))
            .ToList();
        navigations.Should().NotBeEmpty();
        var schemas = document["components"]!["schemas"]!;
        foreach (var (type, name) in navigations)
        {
            var property = schemas[type]?["properties"]?[name];
            property.Should().NotBeNull($"{type}.{name} is a navigation of the model, so its schema lists it");
            (property!["readOnly"]?.GetValue<bool>() ?? false).Should().BeTrue($"{type}.{name} is a navigation, which no body may give");
        }
    }

    [Theory]
    [MemberData(nameof(Versions))]
    public async Task Deep_insert_is_refused_where_the_document_says_read_only(string version)
    {
        await using var shop = await ShopFactory.StartAsync();
        using var client = shop.Client();
        var document = await DocumentAsync(client, version);
        var product = document["components"]!["schemas"]!["LittleMonkeyGene.Samples.Shop.Product"]!["properties"]!;

        using var response = await client.PostAsync(
            "/odata/Products",
            Json("""{"Name":"Chisel","Price":5,"CategoryId":1,"StockLevels":[{"Warehouse":"East","Quantity":1}]}"""),
            Ct);

        product["StockLevels"]!["readOnly"]!.GetValue<bool>().Should().BeTrue();
        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await MessageAsync(response)).Should().Contain("deep insert and @odata.bind are not supported");
    }

    private static bool IsOperation(JsonObject operation)
        => operation["x-ms-docs-operation-type"]?.GetValue<string>() is "action" or "function" or "actionImport" or "functionImport";

    // The operation's parameters and its path's, references resolved.
    private static List<JsonObject> Parameters(JsonNode document, JsonNode item, JsonNode operation)
        => [.. (item["parameters"]?.AsArray() ?? []).Concat(operation["parameters"]?.AsArray() ?? []).Select(p => Dereference(document, p!).AsObject())];

    private static JsonNode Dereference(JsonNode document, JsonNode node)
    {
        while (node["$ref"]?.GetValue<string>() is { } reference)
        {
            node = reference.TrimStart('#', '/').Split('/').Aggregate(document, (n, part) => n[part.Replace("~1", "/", StringComparison.Ordinal)]!);
        }

        return node;
    }

    // Minimal valid values of a query option on a path that ends at an entity of the given type: each property to
    // select or order by and each navigation to expand, so that every one the document lets a client name is requested.
    private static IEnumerable<string> Values(string option, IEdmEntityType? type, string path)
    {
        type.Should().NotBeNull($"{path} lists {option}, so it must end at an entity set, a navigation or an entity collection");
        var key = type!.Key().First().Name;

        // $expand tries every navigation: this converter version writes $expand as a free string array and cannot list
        // per path the navigations that are not expandable (NonExpandableProperties), so a host with such navigations
        // would need the $expand values adjusted to leave them out.
        return option switch
        {
            "$top" => ["1"],
            "$skip" => ["1"],
            "$count" => ["true"],
            "$filter" => [$"{key} eq {key}"],
            "$orderby" => type.StructuralProperties().Where(p => p.Type.IsPrimitive() || p.Type.IsEnum()).SelectMany(p => new[] { p.Name, p.Name + " desc" }),
            "$select" => type.StructuralProperties().Select(p => p.Name),
            "$expand" => type.NavigationProperties().Select(p => p.Name),
            _ => throw new InvalidOperationException($"{path} lists the query option {option}, which the test does not know a value of."),
        };
    }

    // A body from the request body's schema: an entity's writable properties, copied from the entity the path addresses
    // or from the first of the set, with a new key where the client gives it; an action's parameters, a value per type.
    private static async Task<StringContent> BodyAsync(HttpClient client, JsonNode document, PathResolver walker, JsonNode requestBody, string method, string url)
    {
        var schema = Dereference(document, Dereference(document, requestBody)["content"]!["application/json"]!["schema"]!);
        var body = new JsonObject();
        if (EntityType(walker.Model, document, schema) is { } entityType)
        {
            var source = method == "post"
                ? (await GetJsonAsync(client, url + "?$top=1"))["value"]!.AsArray()[0]!.AsObject()
                : await GetJsonAsync(client, url);
            foreach (var (name, property) in schema["properties"]!.AsObject())
            {
                if (property!["readOnly"]?.GetValue<bool>() == true || !source.ContainsKey(name) || property["x-ms-navigationProperty"] is not null)
                {
                    continue;
                }

                var value = source[name]?.DeepClone();
                if (method == "post" && entityType.Key().Any(k => k.Name == name))
                {
                    value = value is JsonValue v && v.GetValueKind() == JsonValueKind.String ? "TRUTH-" + Guid.NewGuid().ToString("N")[..8] : value;
                }

                body[name] = value;
            }
        }
        else
        {
            foreach (var (name, property) in schema["properties"]?.AsObject() ?? [])
            {
                body[name] = SampleValue(document, property!);
            }
        }

        return Json(body.ToJsonString());
    }

    // The entity type a body's schema, a component of the document, describes; none for an action's parameters.
    private static IEdmEntityType? EntityType(IEdmModel model, JsonNode document, JsonNode schema)
        => document["components"]!["schemas"]!.AsObject()
            .Where(s => ReferenceEquals(s.Value, schema))
            .Select(s => model.FindDeclaredType(s.Key) as IEdmEntityType)
            .FirstOrDefault();

    // A value of a parameter's schema: the first number, string or boolean it allows.
    private static JsonNode? SampleValue(JsonNode document, JsonNode schema)
    {
        schema = Dereference(document, schema);
        foreach (var alternative in (schema["oneOf"] ?? schema["anyOf"] ?? schema["allOf"])?.AsArray() ?? [])
        {
            if (SampleValue(document, alternative!) is { } value)
            {
                return value;
            }
        }

        var types = schema["type"] switch
        {
            JsonArray array => array.Select(t => t!.GetValue<string>()).ToList(),
            JsonValue single => [single.GetValue<string>()],
            _ => [],
        };
        if (schema["enum"]?.AsArray().FirstOrDefault(e => e is not null) is { } member)
        {
            return member.DeepClone();
        }

        if (types.Contains("number") || types.Contains("integer"))
        {
            return JsonValue.Create(1);
        }

        if (types.Contains("string"))
        {
            return JsonValue.Create("truth");
        }

        return types.Contains("boolean") ? JsonValue.Create(false) : null;
    }

    private static async Task<HttpResponseMessage> ExpectServedAsync(HttpClient client, HttpMethod method, string url, HttpContent? body, string what)
    {
        using var request = new HttpRequestMessage(method, url) { Content = body };
        var response = await client.SendAsync(request, Ct);
        var status = (int)response.StatusCode;
        response.StatusCode.Should().NotBe(HttpStatusCode.MethodNotAllowed, $"{what} is in the document ({url})");
        if (status is 400 or 404 or 501)
        {
            var message = await MessageAsync(response);
            NotServed.Should().NotContain(m => message.Contains(m, StringComparison.Ordinal), $"{what} is in the document, and {url} was answered {status}: {message}");
        }

        status.Should().BeLessThan(500, $"{what} ({url}) should not fail: {await response.Content.ReadAsStringAsync(Ct)}");
        return response;
    }

    // Each read the document lists must be answered, not only not refused as unsupported: an authorizer or filter that
    // refused every request would otherwise let the test pass. GETs read the seed, so every one can succeed.
    private static async Task ExpectSuccessAsync(HttpClient client, string url, string what)
    {
        using var response = await ExpectServedAsync(client, HttpMethod.Get, url, null, what);
        response.IsSuccessStatusCode.Should().BeTrue($"{what} is in the document, and {url} was answered {(int)response.StatusCode}: {await response.Content.ReadAsStringAsync(Ct)}");
    }

    private static async Task<string> MessageAsync(HttpResponseMessage response)
    {
        var text = await response.Content.ReadAsStringAsync(Ct);
        try
        {
            return JsonNode.Parse(text)?["error"]?["message"]?.GetValue<string>() ?? text;
        }
        catch (JsonException)
        {
            return text;
        }
    }

    private static async Task<JsonObject> GetJsonAsync(HttpClient client, string url)
    {
        using var response = await client.GetAsync(url, Ct);
        response.StatusCode.Should().Be(HttpStatusCode.OK, $"the test reads {url} to build a request");
        return JsonNode.Parse(await response.Content.ReadAsStringAsync(Ct))!.AsObject();
    }

    private static async Task<JsonNode> DocumentAsync(HttpClient client, string version)
    {
        using var response = await client.GetAsync("/odata/$openapi?version=" + version, Ct);
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var document = JsonNode.Parse(await response.Content.ReadAsStringAsync(Ct))!;
        document["openapi"]!.GetValue<string>().Should().StartWith(version);
        return document;
    }

    private static async Task<IEdmModel> ModelAsync(HttpClient client)
    {
        var metadata = await client.GetStringAsync("/odata/$metadata", Ct);
        using var reader = XmlReader.Create(new StringReader(metadata));
        CsdlReader.TryParse(reader, out var model, out var errors).Should().BeTrue(string.Join("; ", errors ?? []));
        return model;
    }

    private static StringContent Json(string json) => new(json, Encoding.UTF8, "application/json");

    /// <summary>
    /// Turns a path of the document into a URL of the sample: each key is the first entity's at that point of the path,
    /// or the one an insert made; each function parameter a value of its schema.
    /// </summary>
    private sealed class PathResolver(HttpClient client, IEdmModel model, JsonNode document)
    {
        private readonly Dictionary<string, JsonObject> _inserted = new(StringComparer.Ordinal);

        internal IEdmModel Model => model;

        internal void Inserted(string setPath, JsonObject entity) => _inserted[setPath] = entity;

        /// <summary>
        /// Gives the URL of a path and the entity type it ends at, if it ends at entities.
        /// </summary>
        internal async Task<(string Url, IEdmEntityType? Type)> ResolveAsync(string path, IReadOnlyList<JsonObject> parameters, bool preferInserted = false)
        {
            var url = new StringBuilder("/odata");
            IEdmEntityType? type = null;
            var first = true;
            foreach (var segment in path.Split('/', StringSplitOptions.RemoveEmptyEntries))
            {
                var open = segment.IndexOf('(', StringComparison.Ordinal);
                var name = open < 0 ? segment : segment[..open];
                var arguments = open < 0 ? null : segment[(open + 1)..^1];
                if (name == "$count")
                {
                    // Its $filter applies to the entities counted.
                    url.Append("/$count");
                    continue;
                }

                var target = first
                    ? (IEdmType?)model.EntityContainer.FindEntitySet(name)?.EntityType
                    : (type?.FindProperty(name) as IEdmNavigationProperty)?.ToEntityType();
                var prefix = url + "/" + name;
                if (target is IEdmEntityType entityType)
                {
                    type = entityType;
                    url.Append('/').Append(name);
                    if (arguments is not null)
                    {
                        var inserted = preferInserted && first && _inserted.TryGetValue("/" + name, out var made) ? made : null;
                        url.Append('(').Append(await KeyAsync(prefix, entityType, inserted)).Append(')');
                    }
                }
                else
                {
                    // An operation: its arguments come from its parameters' schemas, its result's type from the model.
                    url.Append('/').Append(name);
                    if (arguments is not null)
                    {
                        url.Append('(').Append(Arguments(document, arguments, parameters)).Append(')');
                    }

                    var operation = model.SchemaElements.OfType<IEdmOperation>().FirstOrDefault(o => o.Name == name || o.FullName() == name);
                    var result = operation?.ReturnType;
                    type = (result?.IsCollection() == true ? result.AsCollection().ElementType() : result)?.Definition as IEdmEntityType;
                }

                first = false;
            }

            return (url.ToString(), type);
        }

        private static string Arguments(JsonNode document, string template, IReadOnlyList<JsonObject> parameters)
            => string.Join(',', template.Split(',', StringSplitOptions.RemoveEmptyEntries).Select(argument =>
            {
                var name = argument[..argument.IndexOf('=', StringComparison.Ordinal)];
                var parameter = parameters.Single(p => p["name"]!.GetValue<string>() == name);
                var value = SampleValue(document, parameter["schema"]!);
                return value!.GetValueKind() == JsonValueKind.String ? $"{name}='{value}'" : $"{name}={value!.ToJsonString()}";
            }));

        private static string Literal(IEdmStructuralProperty key, JsonNode value)
            => key.Type.IsString()
                ? Uri.EscapeDataString("'" + value.GetValue<string>().Replace("'", "''", StringComparison.Ordinal) + "'")
                : value.ToJsonString();

        private async Task<string> KeyAsync(string collection, IEdmEntityType type, JsonObject? inserted)
        {
            var entity = inserted;
            if (entity is null)
            {
                using var response = await client.GetAsync(collection + "?$top=1", Ct);
                response.StatusCode.Should().Be(HttpStatusCode.OK, $"the test reads the first entity of {collection} for its key");
                var values = JsonNode.Parse(await response.Content.ReadAsStringAsync(Ct))!["value"]!.AsArray();
                values.Should().NotBeEmpty($"the seed must hold an entity at {collection} to request the paths through it");
                entity = values[0]!.AsObject();
            }

            var keys = type.Key().Select(k => (k.Name, Literal: Literal(k, entity[k.Name]!))).ToList();
            return keys.Count == 1 ? keys[0].Literal : string.Join(',', keys.Select(k => $"{k.Name}={k.Literal}"));
        }
    }
}
