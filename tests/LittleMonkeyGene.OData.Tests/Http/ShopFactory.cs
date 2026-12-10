using LittleMonkeyGene.Samples.Shop;
using LittleMonkeyGene.Testing;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace LittleMonkeyGene.OData.Tests.Http;

/// <summary>
/// Hosts the sample shop on a private database of the provider the test run selects, seeded with two tenants' data.
/// The database lives as long as the factory.
/// </summary>
public sealed class ShopFactory : WebApplicationFactory<Program>
{
    private readonly TestDatabase _db;

    private readonly bool _identityKeys;

    private ShopFactory(TestDatabase db, bool identityKeys = false)
    {
        _db = db;
        _identityKeys = identityKeys;
    }

    /// <summary>Gets the database the sample runs on.</summary>
    public TestDatabase Database => _db;

    /// <summary>
    /// Starts the sample on a new seeded database.
    /// </summary>
    /// <param name="bulkProducts">
    /// How many more products to give tenant 1: the first 200 are named <c>Bulk001</c> onwards and cost 1, the rest are
    /// named <c>Spare</c> and cost 2. With 248, tenant 1 sees exactly 250 products.
    /// </param>
    /// <returns>The factory.</returns>
    public static async Task<ShopFactory> StartAsync(int bulkProducts = 0)
    {
        var factory = new ShopFactory(await TestDatabase.CreateAsync());
        try
        {
            await using var scope = factory.Services.CreateAsyncScope();
            var context = scope.ServiceProvider.GetRequiredService<ShopContext>();
            await ShopDatabase.EnsureCreatedAsync(context);
            ShopSeed.Add(context, bulkProducts);
            await context.SaveChangesAsync();
            await factory._db.ResetKeySequencesAsync(context);
            return factory;
        }
        catch
        {
            await factory.DisposeAsync();
            throw;
        }
    }

    /// <summary>
    /// Starts the sample on a new database whose integer keys are the provider's own, IDENTITY columns on SQL Server,
    /// seeded with one category, <c>Tools</c>, whose key the database chooses. No other row is seeded.
    /// </summary>
    /// <returns>The factory and the key of the category.</returns>
    public static async Task<(ShopFactory Factory, int ToolsId)> StartWithIdentityKeysAsync()
    {
        var factory = new ShopFactory(await TestDatabase.CreateAsync(), identityKeys: true);
        try
        {
            await using var scope = factory.Services.CreateAsyncScope();
            var context = scope.ServiceProvider.GetRequiredService<ShopContext>();
            await ShopDatabase.EnsureCreatedAsync(context);
            var tools = new Category { Name = "Tools" };
            context.Categories.Add(tools);
            await context.SaveChangesAsync();
            return (factory, tools.Id);
        }
        catch
        {
            await factory.DisposeAsync();
            throw;
        }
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
        await _db.DisposeAsync();
    }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
        => builder
            .UseSetting("ConnectionStrings:Shop", _db.ConnectionString)
            .UseSetting("Logging:LogLevel:Default", "Warning")
            .ConfigureTestServices(services =>
            {
                services.RemoveAll<IDbContextOptionsConfiguration<ShopContext>>();
                services.RemoveAll<DbContextOptions<ShopContext>>();
                services.AddDbContext<ShopContext>(o => _db.Use(o, keySequences: !_identityKeys));
            });
}
