using System.Net;
using LittleMonkeyGene;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using PackageConsumer;

var builder = WebApplication.CreateBuilder(args);
builder.WebHost.UseUrls("http://127.0.0.1:0");
builder.Services.AddDbContext<ConsumerContext>(options => options.UseSqlite("DataSource=:memory:"));
builder.Services.AddConsumerContextApi();
builder.Services.AddConsumerContextOData();
builder.Services.AddConsumerContextGraphQL();

await using var app = builder.Build();
app.MapOData<ConsumerContext>("odata");
app.MapGraphQLApi<ConsumerContext>("graphql");
await app.StartAsync();

var address = app.Urls.First();
using var client = new HttpClient { BaseAddress = new Uri(address) };
using var response = await client.GetAsync("/odata/$metadata");
var body = await response.Content.ReadAsStringAsync();

// The schema as SDL: Hot Chocolate serves it even where introspection is off (outside Development).
using var schema = await client.GetAsync("/graphql?sdl");
var sdl = await schema.Content.ReadAsStringAsync();
await app.StopAsync();

if (response.StatusCode != HttpStatusCode.OK || !body.Contains("Items", StringComparison.Ordinal))
{
    Console.Error.WriteLine($"$metadata failed: {(int)response.StatusCode} {body}");
    return 1;
}

if (schema.StatusCode != HttpStatusCode.OK || !sdl.Contains("items(", StringComparison.Ordinal))
{
    Console.Error.WriteLine($"GraphQL SDL failed: {(int)schema.StatusCode} {sdl}");
    return 1;
}

Console.WriteLine("package ok");
return 0;

namespace PackageConsumer
{
    public class Item
    {
        public int Id { get; set; }

        public string Name { get; set; } = string.Empty;
    }

    [ApiContext]
    public partial class ConsumerContext(DbContextOptions<ConsumerContext> options) : DbContext(options)
    {
        public DbSet<Item> Items => Set<Item>();
    }
}
