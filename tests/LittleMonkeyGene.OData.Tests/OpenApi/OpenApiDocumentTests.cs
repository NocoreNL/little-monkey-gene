using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using LittleMonkeyGene.Samples.Shop;
using LittleMonkeyGene.Testing;
using LittleMonkeyGene.Testing.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.OpenApi;
using Microsoft.OpenApi.OData;
using TestModels = LittleMonkeyGene.OData.Tests.Models;

namespace LittleMonkeyGene.OData.Tests.OpenApi;

/// <summary>
/// A function bound to a product that returns a collection, which the converter offers <c>$search</c> on.
/// </summary>
public sealed class Similar : IBoundFunction<TestModels.Product, NoArgs, IQueryable<TestModels.Product>>
{
    public IQueryable<TestModels.Product> Invoke(TestModels.Product entity, NoArgs args, FunctionContext context) => null!;
}

/// <summary>
/// The OpenAPI document of the Shop sample's schema, built in-process.
/// </summary>
public sealed class OpenApiDocumentTests
{
    private const string Shop = "LittleMonkeyGene.Samples.Shop.";

    public static TheoryData<string> Versions => ["3.0", "3.1"];

    [Fact]
    public async Task Sample_document_lists_sets_operations_and_types()
    {
        var document = await DocumentAsync(OpenApiSpecVersion.OpenApi3_1);

        document["openapi"]!.GetValue<string>().Should().StartWith("3.1");
        document["servers"]!.AsArray().Should().ContainSingle().Which!["url"]!.GetValue<string>().Should().Be("./");
        Paths(document).Should().Contain(
        [
            "/Products",
            "/Products({Id})",
            "/Products/$count",
            "/Products({Id})/Category",
            "/PriceCount(minPrice={minPrice})",
            "/CheapProducts(maxPrice={maxPrice})",
            "/Products({Id})/Discontinue",
            "/Products/ArchiveDiscontinued",
            "/Categories({Id})/CategorySummary()",
            "/RestockAll",
        ]);
        document["components"]!["schemas"]!.AsObject().Should().ContainKey(Shop + "CategoryStats");
    }

    [Theory]
    [MemberData(nameof(Versions))]
    public async Task Search_is_not_offered(string version)
    {
        var json = await JsonAsync(Version(version));

        Search(JsonNode.Parse(json)!).Should().BeEmpty();
    }

    [Theory]
    [MemberData(nameof(Versions))]
    public void Converter_honours_searchable_false_on_sets(string version)
    {
        var schema = EdmModelFactory.Build(
            ModelOf.Build<TestModels.ShopContext>(),
            TestModels.ShopOData.Sets,
            NullLogger.Instance,
            "LittleMonkeyGene.OData.Tests.Models");

        // Before post-processing: the converter reads SearchRestrictions/Searchable false on the set itself, not only on
        // the target path, so it offers $search on neither the set nor its $count.
        var raw = schema.Model.ConvertToOpenApi(new OpenApiConvertSettings { EnableUnqualifiedCall = true, OpenApiSpecVersion = Version(version) });

        foreach (var path in new[] { "/Products", "/Products/$count", "/Categories", "/Categories/$count" })
        {
            raw.Paths[path].Operations![HttpMethod.Get].Parameters.Should().NotContain(p => p.Name == "$search", path);
        }

        // Through a navigation it reads the navigation property, which carries no annotation, so post-processing
        // still removes $search there.
        raw.Paths["/Categories({Id})/Products"].Operations![HttpMethod.Get].Parameters.Should().Contain(p => p.Name == "$search");
    }

    [Theory]
    [MemberData(nameof(Versions))]
    public void Search_is_not_offered_on_bound_functions(string version)
    {
        var api = new ApiModelBuilder()
            .Entity<TestModels.Category>("Categories", _ => { })
            .Entity<TestModels.Product>("Products", _ => { })
            .BoundFunction<Similar, TestModels.Product, NoArgs, IQueryable<TestModels.Product>>("Similar");
        var schema = EdmModelFactory.Build(
            ModelOf.Build<TestModels.ShopContext>(),
            TestModels.ShopOData.Sets,
            NullLogger.Instance,
            "LittleMonkeyGene.OData.Tests.Models",
            operations: api.Build().Operations,
            entries: [new OperationEntry<NoArgs>("Similar", typeof(Similar), typeof(TestModels.Product), [], [], false, _ => NoArgs.Value)]);
        const string path = "/Products({Id})/Similar()";

        // The converter offers it there, which no set's capabilities can take back.
        var raw = schema.Model.ConvertToOpenApi(new OpenApiConvertSettings { EnableUnqualifiedCall = true, OpenApiSpecVersion = Version(version) });
        raw.Paths[path].Operations![HttpMethod.Get].Parameters.Should().Contain(p => p.Name == "$search");

        var document = JsonNode.Parse(OpenApiDocuments.Build(schema, Version(version), null))!;

        Paths(document).Should().Contain(path);
        Search(document).Should().BeEmpty();
        document["components"]!["parameters"]!.AsObject().Should().NotContainKey("search");
    }

    [Theory]
    [MemberData(nameof(Versions))]
    public async Task Read_only_properties_are_read_only(string version)
    {
        var schemas = (await DocumentAsync(Version(version)))["components"]!["schemas"]!;

        // Product.Id is Core.Computed (a key the database generates); Supplier.Archived is Core.Permissions Read, having
        // no public setter.
        schemas[Shop + "Product"]!["properties"]!["Id"]!["readOnly"]!.GetValue<bool>().Should().BeTrue();
        schemas[Shop + "Supplier"]!["properties"]!["Archived"]!["readOnly"]!.GetValue<bool>().Should().BeTrue();
        schemas[Shop + "Product"]!["properties"]!["Name"]!.AsObject().Should().NotContainKey("readOnly");
    }

    [Fact]
    public async Task Version_3_0_has_no_untyped_nullable()
    {
        var document = await DocumentAsync(OpenApiSpecVersion.OpenApi3_0);

        document["openapi"]!.GetValue<string>().Should().StartWith("3.0");
        var nullable = Nodes(document).OfType<JsonObject>().Where(o => o["nullable"]?.GetValue<bool>() == true).ToList();
        nullable.Should().NotBeEmpty();
        nullable.Should().AllSatisfy(o => (o.ContainsKey("type") || IsReferenceWrapper(o)).Should().BeTrue(o.ToJsonString()));

        // The nullable reference to a product's category, which the converter writes as anyOf a reference and null.
        var category = document["components"]!["schemas"]![Shop + "Product"]!["properties"]!["Category"]!.AsObject();
        category.Should().NotContainKey("anyOf");
        category["allOf"]![0]!["$ref"]!.GetValue<string>().Should().Be("#/components/schemas/" + Shop + "Category");
        category["nullable"]!.GetValue<bool>().Should().BeTrue();
    }

    [Theory]
    [MemberData(nameof(Versions))]
    public async Task Both_versions_validate(string version)
    {
        var json = await JsonAsync(Version(version));

        var (document, diagnostic) = OpenApiDocument.Parse(json, "json");

        document.Should().NotBeNull();
        diagnostic!.SpecificationVersion.Should().Be(Version(version));
        diagnostic.Errors.Should().BeEmpty();
        diagnostic.Warnings.Should().BeEmpty();
    }

    [Theory]
    [MemberData(nameof(Versions))]
    public async Task Nested_only_sets_have_no_top_level_paths(string version)
    {
        var paths = Paths(await DocumentAsync(Version(version)));

        // StockLevels is nested-only: no path starts at it, $count included, which the converter still writes.
        paths.Should().NotContain(p => p.StartsWith("/StockLevels", StringComparison.Ordinal));

        // The navigations into it are served.
        paths.Should().Contain(
        [
            "/Products({Id})/StockLevels",
            "/Products({Id})/StockLevels(ProductId={ProductId},Warehouse={Warehouse})",
            "/Products({Id})/StockLevels/$count",
        ]);
        paths.Should().NotContain(p => p.Contains("$ref", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_hook_changes_the_next_links_of_its_own_document_only()
    {
        await using var shop = await ShopFactory.StartAsync();
        var schema = await SchemaAsync(shop);

        // The converter writes the one shared @odata.nextLink schema into every collection response.
        var first = OpenApiDocuments.Convert(schema, OpenApiSpecVersion.OpenApi3_1);
        foreach (var link in NextLinks(first))
        {
            ((OpenApiSchema)link).Description = "Changed by a hook.";
        }

        var second = OpenApiDocuments.Convert(schema, OpenApiSpecVersion.OpenApi3_1);

        NextLinks(first).Should().NotBeEmpty().And.AllSatisfy(l => l.Description.Should().Be("Changed by a hook."));
        NextLinks(second).Should().NotBeEmpty().And.AllSatisfy(l =>
        {
            l.Should().NotBeSameAs(ODataConstants.OdataNextLink.Value);
            l.Description.Should().BeNull();
        });
        ODataConstants.OdataNextLink.Value.Description.Should().BeNull();
    }

    [Fact]
    public void A_hook_changes_its_own_document_only()
    {
        // The converter shares its @odata.nextLink and @odata.deltaLink schemas between documents. The model has no
        // delta functions, so it writes no delta link; documents are built with both links directly.
        static OpenApiDocument Converted() => new()
        {
            Components = new OpenApiComponents
            {
                Schemas = new Dictionary<string, IOpenApiSchema>
                {
                    ["Base"] = new OpenApiSchema
                    {
                        Properties = new Dictionary<string, IOpenApiSchema>
                        {
                            [ODataConstants.OdataNextLink.Key] = ODataConstants.OdataNextLink.Value,
                            [ODataConstants.OdataDeltaLink.Key] = ODataConstants.OdataDeltaLink.Value,
                        },
                    },
                },
            },
        };
        static IDictionary<string, IOpenApiSchema> Links(OpenApiDocument document) => document.Components!.Schemas!["Base"].Properties!;

        var first = Converted();
        var second = Converted();
        OpenApiPostProcessing.DetachSharedSchemas(first);
        OpenApiPostProcessing.DetachSharedSchemas(second);
        ((OpenApiSchema)Links(first)["@odata.nextLink"]).Description = "Changed by a hook.";
        ((OpenApiSchema)Links(first)["@odata.deltaLink"]).Description = "Changed by a hook.";

        Links(first)["@odata.nextLink"].Should().NotBeSameAs(ODataConstants.OdataNextLink.Value);
        Links(first)["@odata.nextLink"].Type.Should().Be(ODataConstants.OdataNextLink.Value.Type);
        Links(second).Values.Should().AllSatisfy(l => l.Description.Should().BeNull());
        ODataConstants.OdataNextLink.Value.Description.Should().BeNull();
        ODataConstants.OdataDeltaLink.Value.Description.Should().BeNull();
    }

    [Fact]
    public async Task Documents_are_built_once_per_version()
    {
        await using var shop = await ShopFactory.StartAsync();
        var schema = await SchemaAsync(shop);
        var builds = 0;
        var documents = new OpenApiDocumentCache(Hook, e => throw new InvalidOperationException("No build may fail.", e));
        void Hook(OpenApiDocument document)
        {
            Interlocked.Increment(ref builds);

            // Widens the window in which a second build could start.
            Thread.Sleep(50);
        }

        using var start = new ManualResetEventSlim();
        var calls = Enumerable.Range(0, 32)
            .Select(i => i % 2 == 0 ? OpenApiSpecVersion.OpenApi3_0 : OpenApiSpecVersion.OpenApi3_1)
            .Select(v => (Version: v, Task: Task.Run(() =>
            {
                start.Wait(TestContext.Current.CancellationToken);
                return documents.Get(schema, v);
            })))
            .ToList();
        start.Set();
        var built = await Task.WhenAll(calls.Select(c => c.Task));

        builds.Should().Be(2);
        var results = calls.Select(c => c.Version).Zip(built).ToList();
        foreach (var group in results.GroupBy(r => r.First, r => r.Second))
        {
            var first = group.First()!;
            group.Should().AllSatisfy(d => d.Should().BeSameAs(first));
            Encoding.UTF8.GetString(first).Should().Contain(group.Key == OpenApiSpecVersion.OpenApi3_0 ? "\"openapi\": \"3.0" : "\"openapi\": \"3.1");
        }

        documents.Get(schema, OpenApiSpecVersion.OpenApi3_1).Should().BeSameAs(built[1]);
        builds.Should().Be(2);
    }

    [Fact]
    public async Task Hook_failure_is_not_kept()
    {
        await using var shop = await ShopFactory.StartAsync();
        var schema = await SchemaAsync(shop);
        var calls = 0;
        var failures = new List<Exception>();
        var documents = new OpenApiDocumentCache(
            d =>
            {
                if (++calls <= 2)
                {
                    throw new InvalidOperationException("The host's hook failed.");
                }

                d.Info.Title = "Shop";
            },
            failures.Add);

        byte[]? Get() => documents.Get(schema, OpenApiSpecVersion.OpenApi3_1);

        Get().Should().BeNull();
        Get().Should().BeNull();
        calls.Should().Be(2);
        failures.Should().HaveCount(2).And.AllSatisfy(e => e.Should().BeOfType<InvalidOperationException>().Which.Message.Should().Be("The host's hook failed."));
        var document = Get();
        Encoding.UTF8.GetString(document!).Should().Contain("\"title\": \"Shop\"");
        Get().Should().BeSameAs(document);
        calls.Should().Be(3);
        failures.Should().HaveCount(2);
    }

    [Fact]
    public async Task Conversion_failure_is_kept_and_reported_once()
    {
        await using var shop = await ShopFactory.StartAsync();
        var schema = await SchemaAsync(shop);
        var conversions = 0;
        var hooks = 0;
        var failures = new List<Exception>();
        var documents = new OpenApiDocumentCache(
            _ => Interlocked.Increment(ref hooks),
            e =>
            {
                lock (failures)
                {
                    failures.Add(e);
                }
            },
            (s, v) =>
            {
                Interlocked.Increment(ref conversions);
                if (v == OpenApiSpecVersion.OpenApi3_1)
                {
                    // Widens the window in which a second conversion could start.
                    Thread.Sleep(50);
                    throw new InvalidOperationException("The converter failed.");
                }

                return OpenApiDocuments.Convert(s, v);
            });

        using var start = new ManualResetEventSlim();
        var calls = Enumerable.Range(0, 16)
            .Select(_ => Task.Run(() =>
            {
                start.Wait(TestContext.Current.CancellationToken);
                return documents.Get(schema, OpenApiSpecVersion.OpenApi3_1);
            }))
            .ToList();
        start.Set();
        var results = await Task.WhenAll(calls);

        // Concurrent first calls share the one failure, later calls neither convert again nor report again.
        results.Should().AllSatisfy(r => r.Should().BeNull());
        documents.Get(schema, OpenApiSpecVersion.OpenApi3_1).Should().BeNull();
        documents.Get(schema, OpenApiSpecVersion.OpenApi3_1).Should().BeNull();
        conversions.Should().Be(1);
        hooks.Should().Be(0);
        failures.Should().ContainSingle().Which.Should().BeOfType<InvalidOperationException>().Which.Message.Should().Be("The converter failed.");

        // The other version is its own.
        documents.Get(schema, OpenApiSpecVersion.OpenApi3_0).Should().NotBeNull();
        conversions.Should().Be(2);
        hooks.Should().Be(1);
        failures.Should().ContainSingle();
    }

    private static List<IOpenApiSchema> NextLinks(OpenApiDocument document)
    {
        var links = new List<IOpenApiSchema>();
        void Collect(IOpenApiSchema schema)
        {
            if (schema.Properties?.TryGetValue("@odata.nextLink", out var link) == true)
            {
                links.Add(link);
            }

            foreach (var part in schema.AllOf ?? [])
            {
                Collect(part);
            }
        }

        foreach (var schema in document.Components!.Schemas!.Values)
        {
            Collect(schema);
        }

        return links;
    }

    private static OpenApiSpecVersion Version(string version)
        => version == "3.0" ? OpenApiSpecVersion.OpenApi3_0 : OpenApiSpecVersion.OpenApi3_1;

    private static async Task<ODataSchema> SchemaAsync(ShopFactory shop)
        => await shop.Services.GetRequiredService<ODataService<ShopContext>>().GetSchemaAsync();

    private static async Task<string> JsonAsync(OpenApiSpecVersion version)
    {
        await using var shop = await ShopFactory.StartAsync();
        return Encoding.UTF8.GetString(OpenApiDocuments.Build(await SchemaAsync(shop), version, null));
    }

    private static async Task<JsonNode> DocumentAsync(OpenApiSpecVersion version)
        => JsonNode.Parse(await JsonAsync(version))!;

    private static List<string> Paths(JsonNode document) => [.. document["paths"]!.AsObject().Select(p => p.Key)];

    private static IEnumerable<JsonObject> Search(JsonNode document)
        => Nodes(document).OfType<JsonObject>()
            .Where(o => o["name"]?.GetValue<string>() == "$search" || o["$ref"]?.GetValue<string>() == "#/components/parameters/search");

    private static bool IsReferenceWrapper(JsonObject schema)
        => schema["allOf"] is JsonArray { Count: 1 } array && array[0] is JsonObject reference && reference.ContainsKey("$ref");

    private static IEnumerable<JsonNode> Nodes(JsonNode node)
    {
        yield return node;
        IEnumerable<JsonNode?> children = node switch
        {
            JsonObject o => o.Select(p => p.Value),
            JsonArray a => a,
            _ => [],
        };
        foreach (var child in children.OfType<JsonNode>().SelectMany(Nodes))
        {
            yield return child;
        }
    }
}
