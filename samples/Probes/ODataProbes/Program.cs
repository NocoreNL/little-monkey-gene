using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.OData;
using Microsoft.OData.Edm;
using Microsoft.OpenApi.OData;

var mode = args.Length > 0 ? args[0] : "serve";
switch (mode)
{
    case "openapi": await RunOpenApi(); break;
    case "query": RunQuery(); break;
    default: await RunServe(args); break;
}

static EdmModel BuildModel()
{
    var model = new EdmModel();
    var color = new EdmEnumType("NS", "Color");
    color.AddMember("Red", new EdmEnumMemberValue(0));
    color.AddMember("Blue", new EdmEnumMemberValue(1));
    model.AddElement(color);
    var customer = new EdmEntityType("NS", "Customer");
    var id = customer.AddStructuralProperty("Id", EdmPrimitiveTypeKind.Int32, false);
    customer.AddKeys(id);
    customer.AddStructuralProperty("Name", EdmPrimitiveTypeKind.String);
    customer.AddStructuralProperty("Favorite", new EdmEnumTypeReference(color, true));
    var line = new EdmEntityType("NS", "OrderLine");
    var k1 = line.AddStructuralProperty("OrderId", EdmPrimitiveTypeKind.Int32, false);
    var k2 = line.AddStructuralProperty("LineNo", EdmPrimitiveTypeKind.Int32, false);
    line.AddKeys(k1, k2);
    line.AddStructuralProperty("Qty", EdmPrimitiveTypeKind.Int32);
    customer.AddUnidirectionalNavigation(new EdmNavigationPropertyInfo { Name = "Lines", Target = line, TargetMultiplicity = EdmMultiplicity.Many });
    model.AddElement(customer);
    model.AddElement(line);
    var container = new EdmEntityContainer("NS", "Default");
    container.AddEntitySet("Customers", customer);
    container.AddEntitySet("Lines", line);
    model.AddElement(container);
    return model;
}

static string ToJson(Microsoft.OpenApi.OpenApiDocument doc)
{
    var sw = new StringWriter();
    doc.SerializeAsV3(new Microsoft.OpenApi.OpenApiJsonWriter(sw));
    return sw.ToString();
}

static async Task RunOpenApi()
{
    try
    {
        var doc = BuildModel().ConvertToOpenApi(new OpenApiConvertSettings());
        var json = ToJson(doc);
        Console.WriteLine("OPENAPI OK, length " + json.Length);
        Console.WriteLine(json[..Math.Min(300, json.Length)]);
    }
    catch (Exception ex)
    {
        Console.WriteLine("OPENAPI FAILED: " + ex);
    }
}

static void RunQuery()
{
    var step = "init";
    try
    {
        using var db = new ProbeContext();
        step = "schema (raw SQL, avoids design-time EnsureCreated)";
        db.Database.ExecuteSqlRaw("DROP TABLE IF EXISTS Items");
        db.Database.ExecuteSqlRaw("CREATE TABLE Items (Id INTEGER PRIMARY KEY AUTOINCREMENT, Name TEXT NOT NULL, Value INTEGER NOT NULL)");
        step = "insert (SaveChanges)";
        db.Items.AddRange(new Item { Name = "b", Value = 2 }, new Item { Name = "a", Value = 1 }, new Item { Name = "c", Value = 3 });
        db.SaveChanges();
        step = "runtime-composed query (Where captured value, OrderBy, Take)";
        var min = 1;
        var rows = db.Items.Where(i => i.Value > min).OrderBy(i => i.Name).Take(2).ToList();
        Console.WriteLine("QUERY OK: " + string.Join(",", rows.Select(r => r.Name)));
    }
    catch (Exception ex)
    {
        Console.WriteLine("QUERY FAILED at step [" + step + "]: " + ex.GetType().FullName + ": " + ex.Message);
    }
}

static async Task RunServe(string[] args)
{
    var builder = WebApplication.CreateSlimBuilder(args);
    var app = builder.Build();
    var sp = new ServiceCollection().AddDefaultODataServices().BuildServiceProvider();
    var model = BuildModel();
    var set = model.EntityContainer.FindEntitySet("Customers")!;
    var type = (IEdmEntityType)set.EntityType;

    async Task Write(HttpContext ctx, IServiceProvider? provider)
    {
        IODataResponseMessage msg = provider is null ? new HttpResponseMessage(ctx.Response) : new ProviderResponseMessage(ctx.Response, provider);
        ctx.Response.ContentType = "application/json;odata.metadata=minimal";
        var settings = new ODataMessageWriterSettings { ODataUri = new ODataUri { ServiceRoot = new Uri("http://localhost/odata/") } };
        await using var writer = new ODataMessageWriter(msg, settings, model);
        var feedWriter = await writer.CreateODataResourceSetWriterAsync(set, type);
        await feedWriter.WriteStartAsync(new ODataResourceSet());
        for (var n = 1; n <= 2; n++)
        {
            await feedWriter.WriteStartAsync(new ODataResource { Properties = new[] { new ODataProperty { Name = "Id", Value = n }, new ODataProperty { Name = "Name", Value = "c" + n } } });
            await feedWriter.WriteEndAsync();
        }
        await feedWriter.WriteEndAsync();
    }

    app.MapGet("/noprovider", async ctx =>
    {
        try { await Write(ctx, null); }
        catch (Exception ex) { ctx.Response.StatusCode = 500; await ctx.Response.WriteAsync("NOPROVIDER FAILED " + ex.GetType().FullName + ": " + ex.Message); }
    });
    app.MapGet("/provider", async ctx =>
    {
        try { await Write(ctx, sp); }
        catch (Exception ex) { ctx.Response.StatusCode = 500; await ctx.Response.WriteAsync("PROVIDER FAILED " + ex.GetType().FullName + ": " + ex.Message); }
    });
    app.MapGet("/openapi", async ctx =>
    {
        var json = ToJson(BuildModel().ConvertToOpenApi(new OpenApiConvertSettings()));
        ctx.Response.ContentType = "application/json";
        await ctx.Response.WriteAsync(json);
    });
    app.MapGet("/query", ctx =>
    {
        RunQuery();
        return ctx.Response.WriteAsync("see console");
    });
    await app.RunAsync();
}

sealed class ProviderResponseMessage(HttpResponse response, IServiceProvider provider) : HttpResponseMessage(response), IServiceCollectionProvider
{
    public IServiceProvider ServiceProvider => provider;
}

class HttpResponseMessage(HttpResponse response) : IODataResponseMessage
{
    public int StatusCode { get => response.StatusCode; set => response.StatusCode = value; }
    public IEnumerable<KeyValuePair<string, string>> Headers => response.Headers.Select(h => new KeyValuePair<string, string>(h.Key, h.Value.ToString()));
    public string? GetHeader(string headerName) => response.Headers.TryGetValue(headerName, out var v) ? v.ToString() : null;
    public void SetHeader(string headerName, string? headerValue) => response.Headers[headerName] = headerValue;
    public Stream GetStream() { Console.WriteLine("SYNC GetStream called"); return response.Body; }
    public Task<Stream> GetStreamAsync(CancellationToken cancellationToken = default) => Task.FromResult(response.Body);
}

sealed class Item { public int Id { get; set; } public string Name { get; set; } = ""; public int Value { get; set; } }

sealed class ProbeContext : DbContext
{
    public DbSet<Item> Items => Set<Item>();
    protected override void OnConfiguring(DbContextOptionsBuilder o) => o.UseSqlite("Data Source=probe.db");
}
