// Throwaway probes for spike 2. Results: docs/spike-2-findings.md.
//
//   dotnet run --project samples/Probes/GraphQLProbes                    schema, execution, projection probes
//   dotnet run --project samples/Probes/GraphQLProbes -- --autofac       the same under AutofacServiceProviderFactory
//   dotnet run --project samples/Probes/GraphQLProbes -- --resolver-scope  keep Hot Chocolate's default DI scope
//   dotnet run --project samples/Probes/GraphQLProbes -- --sql           print the projection DDL (JIT only)
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net.Http.Headers;
using System.Text;
using Autofac.Extensions.DependencyInjection;
using GraphQLProbes;
using GraphQLProbes.Shop;
using HotChocolate;
using HotChocolate.AspNetCore;
using HotChocolate.Execution;
using HotChocolate.Execution.Configuration;
using HotChocolate.Execution.Processing;
using HotChocolate.Language;
using HotChocolate.Resolvers;
using HotChocolate.Types;
using HotChocolate.Types.Descriptors;
using HotChocolate.Types.Descriptors.Configurations;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.EntityFrameworkCore;

var autofac = args.Contains("--autofac");
var resolverScope = args.Contains("--resolver-scope");
var serverDefaults = args.Contains("--server-defaults");
var costOff = args.Contains("--cost-off");
var costHigh = args.Contains("--cost-high");

if (args.Contains("--sql"))
{
    await using var ddl = new ProbeShopContext(new DbContextOptionsBuilder<ProbeShopContext>().UseSqlite("Data Source=:memory:").Options);
    Console.WriteLine(ddl.Database.GenerateCreateScript());
    return 0;
}

Console.WriteLine($"== Host: {(autofac ? "Autofac" : "Microsoft DI")}, query DI scope: {(resolverScope ? "HC default (Resolver)" : "Request")}, server options: {(serverDefaults ? "HC defaults" : "batching None, tool off")}, dynamic code: {System.Runtime.CompilerServices.RuntimeFeature.IsDynamicCodeSupported}");

var builder = WebApplication.CreateSlimBuilder(args);
if (autofac)
{
    builder.Host.UseServiceProviderFactory(new AutofacServiceProviderFactory());
}

builder.WebHost.UseUrls("http://127.0.0.1:0");
builder.Logging.SetMinimumLevel(LogLevel.Warning);
builder.Services.AddScoped<ScopedThing>();

builder.Services
    .AddGraphQLServer("probe")
    .AddTypeModule(_ => new ProbeTypeModule())
    .ModifyOptions(o =>
    {
        if (!resolverScope)
        {
            o.DefaultQueryDependencyInjectionScope = DependencyInjectionScope.Request;
        }
    })
    .DisableIntrospection(false)
    .ModifyCostOptions(o =>
    {
        // HotChocolate.CostAnalysis.CostOptions
        if (costOff)
        {
            o.EnforceCostLimits = false;
        }

        if (costHigh)
        {
            o.MaxFieldCost = 100_000;
            o.MaxTypeCost = 1_000_000;
        }

        Console.WriteLine($"CostOptions: EnforceCostLimits={o.EnforceCostLimits} MaxFieldCost={o.MaxFieldCost} MaxTypeCost={o.MaxTypeCost} DefaultResolverCost={o.DefaultResolverCost}");
    })
    .ModifyServerOptions(o =>
    {
        if (!serverDefaults)
        {
            o.Batching = AllowedBatching.None;
            o.Tool.Enable = false;
        }
    })
    .AddHttpRequestInterceptor(_ => new ProbeInterceptor());

var app = builder.Build();
app.MapGraphQL("/graphql", schemaName: "probe");
await app.StartAsync();
var address = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.First();
using var http = new HttpClient { BaseAddress = new Uri(address) };

var failures = 0;

async Task<string> Post(string body, string? costHeader = null, string accept = "application/graphql-response+json")
{
    using var request = new HttpRequestMessage(HttpMethod.Post, "/graphql")
    {
        Content = new StringContent(body, Encoding.UTF8, "application/json"),
    };
    request.Headers.Accept.ParseAdd(accept);
    if (costHeader is not null)
    {
        request.Headers.Add("GraphQL-Cost", costHeader);
    }

    using var response = await http.SendAsync(request);
    var text = await response.Content.ReadAsStringAsync();
    return $"{(int)response.StatusCode} {text}";
}

async Task Step(string name, Func<Task> body)
{
    Console.WriteLine($"-- {name}");
    try
    {
        await body();
    }
    catch (Exception e)
    {
        failures++;
        Console.WriteLine($"FAILED {name}: {e}");
    }
}

static string Q(string query, string? variables = null)
    => "{\"query\":" + System.Text.Json.JsonSerializer.Serialize(query, ProbeJson.Default.String)
        + (variables is null ? string.Empty : ",\"variables\":" + variables) + "}";

// ---- Schema probe
await Step("SDL (GET /graphql?sdl)", async () =>
{
    var sdl = await http.GetStringAsync("/graphql?sdl");
    Console.WriteLine(sdl);
});

await Step("items with nested resolvers", async () =>
    Console.WriteLine(await Post(Q("{ items { id name related { id name } } }"))));

await Step("selection: aliases, fragments, @skip/@include", async () =>
{
    var query = """
        query ($skip: Boolean!, $inc: Boolean!) {
          items {
            a: name
            b: name
            ...F
            ... on Item { related { name } }
            id @skip(if: $skip)
            related @include(if: $inc) { id x: id }
          }
        }
        fragment F on Item { id related { id } }
        """;
    Console.WriteLine(await Post(Q(query, "{\"skip\":true,\"inc\":true}")));
    Console.WriteLine("selection seen by the items resolver: " + SelectionLog.Last);
    Console.WriteLine(await Post(Q(query, "{\"skip\":false,\"inc\":false}")));
    Console.WriteLine("selection seen by the items resolver: " + SelectionLog.Last);
});

await Step("cost report (GraphQL-Cost: report)", async () =>
{
    Console.WriteLine(await Post(Q("{ items { id related { id } } }"), "report"));
    Console.WriteLine(await Post(Q("{ items { idAsync } }"), "report"));
    Console.WriteLine(await Post(Q("{ items { idAsync related { idAsync } } }"), "report"));
});

await Step("cost of nested lists (assumed 50) under a sliced root list", async () =>
{
    foreach (var q in new[]
    {
        "{ page { id } }",
        "{ page(first: 100) { id children { id } } }",
        "{ page(first: 10) { id children { id } } }",
        "{ page(first: 100) { children { children { id } } } }",
        "{ page(first: 10) { children { children { id } } } }",
        "{ page(first: 1) { children { children { id } } } }",
        "{ page(first: 100) { idAsync } }",
    })
    {
        Console.WriteLine(q + " => " + await Post(Q(q), "report"));
    }
});

await Step("cost limits (run with --cost-off / --cost-high)", async () =>
{
    const string nested = "{ page(first: 10) { children { children { id } } } }";
    Console.WriteLine(nested + " without header => " + await Post(Q(nested)));
    Console.WriteLine(nested + " GraphQL-Cost: report => " + await Post(Q(nested), "report"));
    const string deep = "{ page(first: 100) { children { children { id } } } }";
    Console.WriteLine(deep + " GraphQL-Cost: report => " + await Post(Q(deep), "report"));
});

await Step("field cycle depth (default security rule)", async () =>
{
    Console.WriteLine(await Post(Q("{ items { related { related { related { id } } } } }")));
    Console.WriteLine(await Post(Q("{ items { related { related { related { related { id } } } } } }")));
});

await Step("introspection", async () =>
    Console.WriteLine(await Post(Q("{ __schema { queryType { name } types { name } } }"))));

await Step("enum from configuration, argument literal", async () =>
{
    Console.WriteLine(await Post(Q("{ echoStatus(value: ACTIVE) }")));
    Console.WriteLine(await Post(Q("query($v: ProductStatus!) { echoStatus(value: $v) }", "{\"v\":\"RETIRED\"}")));
    Console.WriteLine(await Post(Q("{ argumentLiteral(where: 42) }")));
    Console.WriteLine(await Post(Q("query($w: Int) { argumentLiteral(where: $w) }", "{\"w\":7}")));
});

// ---- Execution probe
await Step("parallel root fields", async () =>
    Console.WriteLine(await Post(Q("{ slowA slowB }"))));

await Step("DI scope of root fields", async () =>
    Console.WriteLine(await Post(Q("{ scopedA scopedB }"))));

await Step("per-request object from IHttpRequestInterceptor", async () =>
{
    Console.WriteLine(await Post(Q("{ intercepted }")));
    Console.WriteLine(await Post(Q("{ intercepted }")));
});

await Step("HTTP request batching (JSON array)", async () =>
    Console.WriteLine(await Post("[" + Q("{ slowA }") + "," + Q("{ slowB }") + "]")));

await Step("HTTP variable batching (variables array)", async () =>
    Console.WriteLine(await Post(Q("query($s: Boolean!) { items { id @skip(if: $s) } }", "[{\"s\":true},{\"s\":false}]"), accept: "application/jsonl, application/graphql-response+json")));

await Step("Nitro tool (GET /graphql with Accept: text/html)", async () =>
{
    using var request = new HttpRequestMessage(HttpMethod.Get, "/graphql");
    request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("text/html"));
    using var response = await http.SendAsync(request);
    var text = await response.Content.ReadAsStringAsync();
    Console.WriteLine($"{(int)response.StatusCode} {text[..Math.Min(200, text.Length)]}");
});

await app.StopAsync();

// ---- Projection probe
await Step("guarded projection in EF Core", () => ProjectionProbe.RunAsync());

Console.WriteLine(failures == 0 ? "== ALL STEPS RAN" : $"== {failures} STEP(S) FAILED");
return failures == 0 ? 0 : 1;

namespace GraphQLProbes
{
    using System.Text.Json.Serialization;

    public sealed record Item(int Id, string Name);

    public sealed class ScopedThing
    {
        public Guid Id { get; } = Guid.NewGuid();

        public string Short => Id.ToString()[..8];
    }

    public sealed record PerRequest(string Value);

    [JsonSerializable(typeof(string))]
    internal sealed partial class ProbeJson : JsonSerializerContext;

    internal static class SelectionLog
    {
        public static string Last { get; set; } = string.Empty;
    }

    public sealed class ProbeInterceptor : DefaultHttpRequestInterceptor
    {
        private static int counter;

        public override ValueTask OnCreateAsync(HttpContext context, IRequestExecutor requestExecutor, OperationRequestBuilder requestBuilder, CancellationToken cancellationToken)
        {
            var value = new PerRequest($"request #{Interlocked.Increment(ref counter)}");
            requestBuilder.Features.Set(value);
            requestBuilder.SetGlobalState("probe.perRequest", value);
            context.Items["probe.perRequest"] = value;
            return base.OnCreateAsync(context, requestExecutor, requestBuilder, cancellationToken);
        }
    }

    public sealed class ProbeTypeModule : ITypeModule
    {
        private static readonly Item[] Items = [new(1, "one"), new(2, "two")];

        public event EventHandler<EventArgs>? TypesChanged;

        public ValueTask<IReadOnlyCollection<ITypeSystemMember>> CreateTypesAsync(IDescriptorContext context, CancellationToken cancellationToken)
        {
            _ = TypesChanged;

            var item = new ObjectTypeConfiguration("Item", "An item.", typeof(Item));
            item.Fields.Add(new ObjectFieldConfiguration(
                "id",
                type: TypeReference.Parse("Int!"),
                pureResolver: static ctx => ctx.Parent<Item>().Id));
            item.Fields.Add(new ObjectFieldConfiguration(
                "idAsync",
                type: TypeReference.Parse("Int!"),
                resolver: static ctx => new ValueTask<object?>(ctx.Parent<Item>().Id)));
            item.Fields.Add(new ObjectFieldConfiguration(
                "name",
                type: TypeReference.Parse("String!"),
                pureResolver: static ctx => ctx.Parent<Item>().Name));
            item.Fields.Add(new ObjectFieldConfiguration(
                "related",
                type: TypeReference.Parse("Item"),
                pureResolver: static ctx => Items[ctx.Parent<Item>().Id % Items.Length]));

            // A nested list with an assumed size, read from the parent (pure, as the adapter's nested fields will be).
            var children = new ObjectFieldConfiguration(
                "children",
                type: TypeReference.Parse("[Item!]!"),
                pureResolver: static ctx => Items);
            children.Directives.Add(new DirectiveConfiguration(new DirectiveNode("listSize", new ArgumentNode("assumedSize", 50))));
            item.Fields.Add(children);

            var query = new ObjectTypeConfiguration("Query");

            // A root list sliced by first (as a connection's nodes would be), default 100.
            var page = new ObjectFieldConfiguration(
                "page",
                type: TypeReference.Parse("[Item!]!"),
                resolver: static ctx => new ValueTask<object?>(Items));
            page.Arguments.Add(new ArgumentConfiguration("first", type: TypeReference.Parse("Int")));
            page.Directives.Add(new DirectiveConfiguration(new DirectiveNode(
                "listSize",
                new ArgumentNode("slicingArguments", new ListValueNode(new StringValueNode("first"))),
                new ArgumentNode("slicingArgumentDefaultValue", 100),
                new ArgumentNode("requireOneSlicingArgument", false))));
            query.Fields.Add(page);
            var items = new ObjectFieldConfiguration(
                "items",
                type: TypeReference.Parse("[Item!]!"),
                resolver: static ctx =>
                {
                    SelectionLog.Last = Describe(ctx, ctx.Selection);
                    return new ValueTask<object?>(Items);
                });
            items.Directives.Add(new DirectiveConfiguration(new DirectiveNode("listSize", new ArgumentNode("assumedSize", 50))));
            items.Directives.Add(new DirectiveConfiguration(new DirectiveNode("cost", new ArgumentNode("weight", "7"))));
            query.Fields.Add(items);

            query.Fields.Add(new ObjectFieldConfiguration("slowA", type: TypeReference.Parse("String!"), resolver: static ctx => Slow("A")));
            query.Fields.Add(new ObjectFieldConfiguration("slowB", type: TypeReference.Parse("String!"), resolver: static ctx => Slow("B")));
            query.Fields.Add(new ObjectFieldConfiguration("scopedA", type: TypeReference.Parse("String!"), resolver: static ctx => Scoped(ctx)));
            query.Fields.Add(new ObjectFieldConfiguration("scopedB", type: TypeReference.Parse("String!"), resolver: static ctx => Scoped(ctx)));
            query.Fields.Add(new ObjectFieldConfiguration("intercepted", type: TypeReference.Parse("String!"), resolver: static ctx =>
            {
                var fromFeatures = ctx.Features.Get<PerRequest>()?.Value ?? "(none)";
                var fromOperationFeatures = ctx.Operation.Features.Get<PerRequest>()?.Value ?? "(none)";
                var fromState = ctx.ContextData.TryGetValue("probe.perRequest", out var s) ? ((PerRequest)s!).Value : "(none)";
                var http = ctx.ContextData.TryGetValue("HttpContext", out var h) ? (HttpContext?)h : null;
                var fromItems = http?.Items["probe.perRequest"] is PerRequest p ? p.Value : "(none)";
                var httpFeature = ctx.Features.Get<HttpContext>() is null ? "no" : "yes";
                return new ValueTask<object?>(
                    $"ctx.Features={fromFeatures}; ctx.Operation.Features={fromOperationFeatures}; ctx.ContextData={fromState}; HttpContext.Items={fromItems}; ctx.Features.Get<HttpContext>={httpFeature}");
            }));

            // An enum built from configuration with explicit values (no Enum.GetValues), output and input.
            var status = new EnumTypeConfiguration("ProductStatus", runtimeType: typeof(ProductStatus));
            status.Values.Add(new EnumValueConfiguration("ACTIVE", runtimeValue: ProductStatus.Active));
            status.Values.Add(new EnumValueConfiguration("RETIRED", runtimeValue: ProductStatus.Retired));
            var echo = new ObjectFieldConfiguration(
                "echoStatus",
                type: TypeReference.Parse("ProductStatus!"),
                resolver: static ctx =>
                {
                    var value = ctx.ArgumentValue<ProductStatus>("value");
                    var literal = ctx.ArgumentLiteral<IValueNode>("value");
                    return new ValueTask<object?>(value == ProductStatus.Active ? ProductStatus.Retired : ProductStatus.Active);
                });
            echo.Arguments.Add(new ArgumentConfiguration("value", type: TypeReference.Parse("ProductStatus!")));
            query.Fields.Add(echo);
            var literalField = new ObjectFieldConfiguration(
                "argumentLiteral",
                type: TypeReference.Parse("String!"),
                resolver: static ctx =>
                {
                    var node = ctx.ArgumentLiteral<IValueNode>("where");
                    return new ValueTask<object?>($"{node.Kind}: {node}");
                });
            literalField.Arguments.Add(new ArgumentConfiguration("where", type: TypeReference.Parse("Int")));
            query.Fields.Add(literalField);

            IReadOnlyCollection<ITypeSystemMember> types = [ObjectType.CreateUnsafe(item), ObjectType.CreateUnsafe(query), EnumType.CreateUnsafe(status)];
            return new ValueTask<IReadOnlyCollection<ITypeSystemMember>>(types);
        }

        private static async ValueTask<object?> Slow(string name)
        {
            var start = Stopwatch.GetTimestamp();
            var startUtc = DateTime.UtcNow;
            await Task.Delay(300);
            return $"{name} start={startUtc:HH:mm:ss.fff} end={DateTime.UtcNow:HH:mm:ss.fff} took={Stopwatch.GetElapsedTime(start).TotalMilliseconds:F0}ms thread={Environment.CurrentManagedThreadId}";
        }

        private static async ValueTask<object?> Scoped(IResolverContext ctx)
        {
            await Task.Yield();
            var http = ctx.ContextData.TryGetValue("HttpContext", out var h) ? (HttpContext?)h : null;
            var services = ctx.Services.GetRequiredService<ScopedThing>().Short;
            var requestServices = ctx.RequestServices.GetRequiredService<ScopedThing>().Short;
            var httpServices = http?.RequestServices.GetRequiredService<ScopedThing>().Short ?? "(no HttpContext)";
            return $"field={ctx.Selection.Field.Name} scope={ctx.Selection.Field.DependencyInjectionScope} ctx.Services={services} ctx.RequestServices={requestServices} HttpContext.RequestServices={httpServices} sameProvider={ReferenceEquals(ctx.Services, http?.RequestServices)} provider={ctx.Services.GetType().Name}";
        }

        // Walks the compiled operation: GetSelections applies @skip/@include for this request, merges fragments and
        // keeps one selection per response name.
        private static string Describe(IResolverContext ctx, Selection selection)
        {
            var type = (ObjectType)selection.Type.NamedType();
            var parts = new List<string>();
            foreach (var child in ctx.GetSelections(type, selection))
            {
                var part = child.ResponseName == child.Field.Name ? child.Field.Name : $"{child.ResponseName}:{child.Field.Name}";
                if (!child.IsLeaf)
                {
                    part += " " + Describe(ctx, child);
                }

                parts.Add(part);
            }

            return "{ " + string.Join(", ", parts) + " }";
        }
    }

    public static class ProjectionProbe
    {
        private const string Ddl = """
            CREATE TABLE "Categories" ("Id" INTEGER NOT NULL CONSTRAINT "PK_Categories" PRIMARY KEY AUTOINCREMENT, "Name" TEXT NOT NULL);
            CREATE TABLE "Suppliers" ("Code" TEXT NOT NULL CONSTRAINT "PK_Suppliers" PRIMARY KEY, "Name" TEXT NOT NULL);
            CREATE TABLE "Products" ("Id" INTEGER NOT NULL CONSTRAINT "PK_Products" PRIMARY KEY AUTOINCREMENT, "Name" TEXT NOT NULL, "Price" REAL NOT NULL, "Discontinued" INTEGER NOT NULL, "Status" INTEGER NOT NULL, "TenantId" INTEGER NOT NULL, "CategoryId" INTEGER NOT NULL, CONSTRAINT "FK_Products_Categories_CategoryId" FOREIGN KEY ("CategoryId") REFERENCES "Categories" ("Id") ON DELETE CASCADE);
            CREATE TABLE "StockLevels" ("ProductId" INTEGER NOT NULL, "Warehouse" TEXT NOT NULL, "Quantity" INTEGER NOT NULL, CONSTRAINT "PK_StockLevels" PRIMARY KEY ("ProductId", "Warehouse"), CONSTRAINT "FK_StockLevels_Products_ProductId" FOREIGN KEY ("ProductId") REFERENCES "Products" ("Id") ON DELETE CASCADE);
            INSERT INTO "Categories" ("Id", "Name") VALUES (1, 'Tools'), (2, 'Archive'), (3, 'Garden');
            INSERT INTO "Products" ("Id", "Name", "Price", "Discontinued", "Status", "TenantId", "CategoryId") VALUES
              (1, 'Hammer', 10, 0, 0, 1, 1), (2, 'Drill', 50, 0, 0, 2, 1), (3, 'Old saw', 5, 1, 0, 1, 2), (4, 'Rake', 15, 0, 0, 1, 3);
            INSERT INTO "StockLevels" ("ProductId", "Warehouse", "Quantity") VALUES (1, 'A', 5), (1, 'B', 0), (2, 'A', 9), (4, 'A', 3);
            """;

        public static async Task RunAsync()
        {
            await using var connection = new Microsoft.Data.Sqlite.SqliteConnection("Data Source=:memory:");
            await connection.OpenAsync();
            await using (var command = connection.CreateCommand())
            {
                command.CommandText = Ddl;
                await command.ExecuteNonQueryAsync();
            }

            var sql = new List<string>();
            var options = new DbContextOptionsBuilder<ProbeShopContext>()
                .UseSqlite(connection)
#if COMPILED_MODEL
                .UseModel(GraphQLProbes.CompiledModels.ProbeShopContextModel.Instance)
#endif
                .LogTo(m => sql.Add(m), [Microsoft.EntityFrameworkCore.Diagnostics.RelationalEventId.CommandExecuted])
                .Options;
            await using var db = new ProbeShopContext(options);

            async Task Run<T>(string name, IQueryable<T> query, Func<List<T>, string> show)
            {
                Console.WriteLine($"--- {name}");
                sql.Clear();
                try
                {
                    Console.WriteLine("ToQueryString:\n" + query.ToQueryString());
                    var rows = await query.ToListAsync();
                    Console.WriteLine("Result: " + show(rows));
                    Console.WriteLine("Executed:\n" + string.Join("\n", sql));
                }
                catch (Exception e)
                {
                    Console.WriteLine($"FAILED {name}: {e.GetType().FullName}: {e.Message}");
                    Console.WriteLine(e.StackTrace);
                }
            }

            static string ShowCategories(List<Category> rows) => string.Join(
                "; ",
                rows.Select(c => $"{c.Id}:{c.Name}[{string.Join(", ", c.Products.Select(p => $"{p.Id}:{p.Name} cat={(p.Category is null ? "null" : $"{p.Category.Id}:{p.Category.Name}")} stock={(p.StockLevels.Count == 0 ? "-" : string.Join("/", p.StockLevels.Select(s => $"{s.Warehouse}={s.Quantity}")))}"))}]"));

            // 1. The brief's shape, verbatim: literals as C# constants.
            await Run(
                "brief shape, constants",
                db.Categories.Select(c => new Category
                {
                    Id = c.Id,
                    Name = c.Name,
                    Products = c.Products.Where(p => p.TenantId == 1).Select(p => new Product
                    {
                        Id = p.Id,
                        Name = p.Name,
                        Category = p.Category != null && p.Category.Name != "Archive" ? new Category { Id = p.Category.Id, Name = p.Category.Name } : null!,
                    }).ToList(),
                }),
                ShowCategories);

            // 2. The same with the values captured (what Core's Literals.Of produces: a member read on a closure).
            var tenant = 1;
            var archive = "Archive";
            var minimum = 1;
            await Run(
                "captured values, two levels (stock levels under products)",
                db.Categories.Select(c => new Category
                {
                    Id = c.Id,
                    Name = c.Name,
                    Products = c.Products.Where(p => p.TenantId == tenant).Select(p => new Product
                    {
                        Id = p.Id,
                        Name = p.Name,
                        Category = p.Category != null && p.Category.Name != archive ? new Category { Id = p.Category.Id, Name = p.Category.Name } : null!,
                        StockLevels = p.StockLevels.Where(s => s.Quantity >= minimum).Select(s => new StockLevel { ProductId = s.ProductId, Warehouse = s.Warehouse, Quantity = s.Quantity }).ToList(),
                    }).ToList(),
                }),
                ShowCategories);

            // 3. A reference navigation at the root (product -> category -> products), the guarded reference one level down.
            await Run(
                "reference at the root, collection under it",
                db.Products.Where(p => p.TenantId == tenant).Select(p => new Product
                {
                    Id = p.Id,
                    Name = p.Name,
                    Category = p.Category != null && p.Category.Name != archive
                        ? new Category
                        {
                            Id = p.Category.Id,
                            Name = p.Category.Name,
                            Products = p.Category.Products.Where(q => q.TenantId == tenant).Select(q => new Product { Id = q.Id, Name = q.Name }).ToList(),
                        }
                        : null!,
                }),
                rows => string.Join("; ", rows.Select(p => $"{p.Id}:{p.Name} cat={(p.Category is null ? "null" : $"{p.Category.Name}[{string.Join(",", p.Category.Products.Select(q => q.Name))}]")}")));
        }
    }
}
