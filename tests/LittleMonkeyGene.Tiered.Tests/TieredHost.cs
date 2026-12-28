using System.Security.Claims;
using LittleMonkeyGene.Samples.Tiered.Api;
using LittleMonkeyGene.Samples.Tiered.Data;
using LittleMonkeyGene.Testing;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace LittleMonkeyGene.Tiered.Tests;

/// <summary>
/// A web application on <see cref="TestServer"/> that serves the tiered sample's <see cref="InventoryContext"/> over
/// OData at <c>/odata</c> and GraphQL at <c>/graphql</c>, through the classes the generator wrote for
/// <see cref="InventoryApi"/>, on the provider the test run selects. Two warehouses hold three items.
/// </summary>
internal sealed class TieredHost : IAsyncDisposable
{
    private readonly WebApplication _app;
    private readonly TestDatabase _db;

    private TieredHost(WebApplication app, TestDatabase db)
    {
        _app = app;
        _db = db;
        Client = app.GetTestClient();
    }

    /// <summary>Gets the user every request and every in-process call runs as.</summary>
    public static ClaimsPrincipal Alice { get; } = new(new ClaimsIdentity([new Claim(ClaimTypes.Name, "alice")], "test"));

    public HttpClient Client { get; }

    public IServiceProvider Services => _app.Services;

    public static async Task<TieredHost> StartAsync()
    {
        var db = await TestDatabase.CreateAsync();

        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseTestServer();
        builder.Services.AddDbContext<InventoryContext>(o => db.Use(o, sharedConnection: true));
        builder.Services.AddInventoryContextOData();
        builder.Services.AddInventoryContextGraphQL().DisableIntrospection(false);

        var app = builder.Build();

        // Stands in for authentication: every request runs as Alice.
        app.Use((http, next) =>
        {
            http.User = Alice;
            return next(http);
        });
        app.MapOData<InventoryContext>("odata");
        app.MapGraphQLApi<InventoryContext>("graphql");
        try
        {
            await using (var scope = app.Services.CreateAsyncScope())
            {
                var context = scope.ServiceProvider.GetRequiredService<InventoryContext>();
                await context.Database.EnsureCreatedAsync();
                var north = new Warehouse { Id = 1, Name = "North" };
                var south = new Warehouse { Id = 2, Name = "South" };
                context.Warehouses.AddRange(north, south);
                context.Items.AddRange(
                    new Item { Id = 1, Name = "Bolt", Quantity = 100, Warehouse = north },
                    new Item { Id = 2, Name = "Nut", Quantity = 250, Warehouse = north },
                    new Item { Id = 3, Name = "Washer", Quantity = 75, Warehouse = south });
                context.AuditRecords.Add(new AuditRecord { Id = 1, Text = "Seeded" });
                await context.SaveChangesAsync();
                await db.ResetKeySequencesAsync(context);
            }

            await app.StartAsync();
        }
        catch
        {
            await app.DisposeAsync();
            await db.DisposeAsync();
            throw;
        }

        return new TieredHost(app, db);
    }

    public async ValueTask DisposeAsync()
    {
        Client.Dispose();
        await _app.DisposeAsync();
        await _db.DisposeAsync();
    }
}
