using LittleMonkeyGene.Samples.Shop;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;

namespace LittleMonkeyGene.OData.Tests.Http;

/// <summary>
/// Hosts the sample shop on a private SQLite database in memory, seeded with two tenants' data. The database lives
/// as long as the factory, which holds a connection open to it.
/// </summary>
public sealed class ShopFactory : WebApplicationFactory<Program>
{
    private readonly string _connectionString = $"Data Source=shop-{Guid.NewGuid():N};Mode=Memory;Cache=Shared";
    private readonly SqliteConnection _keepAlive;

    private ShopFactory()
    {
        _keepAlive = new SqliteConnection(_connectionString);
    }

    /// <summary>
    /// Starts the sample on a new seeded database.
    /// </summary>
    /// <returns>The factory.</returns>
    public static async Task<ShopFactory> StartAsync()
    {
        var factory = new ShopFactory();
        await factory._keepAlive.OpenAsync();
        await using var scope = factory.Services.CreateAsyncScope();
        var context = scope.ServiceProvider.GetRequiredService<ShopContext>();
        await context.Database.EnsureCreatedAsync();
        Seed(context);
        await context.SaveChangesAsync();
        return factory;
    }

    /// <summary>
    /// Creates a client that sends <c>X-User</c> and <c>X-Tenant</c> when they are given.
    /// </summary>
    /// <param name="user">The user's name, or <see langword="null"/> for an anonymous client.</param>
    /// <param name="tenant">The tenant header's value, or <see langword="null"/> for none.</param>
    /// <returns>The client.</returns>
    public HttpClient Client(string? user = "alice", string? tenant = "1")
    {
        var client = CreateClient();
        if (user is not null)
        {
            client.DefaultRequestHeaders.Add(HeaderAuthenticationHandler.UserHeader, user);
        }

        if (tenant is not null)
        {
            client.DefaultRequestHeaders.Add("X-Tenant", tenant);
        }

        return client;
    }

    public override async ValueTask DisposeAsync()
    {
        await base.DisposeAsync();
        await _keepAlive.DisposeAsync();
    }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
        => builder
            .UseSetting("ConnectionStrings:Shop", _connectionString)
            .UseSetting("Logging:LogLevel:Default", "Warning");

    private static void Seed(ShopContext context)
    {
        var tools = new Category { Id = 1, Name = "Tools" };
        var garden = new Category { Id = 2, Name = "Garden" };
        context.Categories.AddRange(tools, garden);
        context.Products.AddRange(
            new Product { Id = 1, Name = "Hammer", Price = 10.0, TenantId = 1, Category = tools },
            new Product { Id = 2, Name = "Saw", Price = 20.0, Discontinued = true, TenantId = 1, Category = tools },
            new Product { Id = 3, Name = "Drill", Price = 30.0, TenantId = 2, Category = tools });
        context.Suppliers.AddRange(
            new Supplier { Code = "A/B", Name = "Slash Supplies" },
            new Supplier { Code = "O'Brien", Name = "O'Brien and Sons" });
        context.StockLevels.AddRange(
            new StockLevel { ProductId = 1, Warehouse = "North", Quantity = 5 },
            new StockLevel { ProductId = 1, Warehouse = "South", Quantity = 0 });
    }
}
