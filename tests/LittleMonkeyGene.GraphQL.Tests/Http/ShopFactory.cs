using Autofac.Extensions.DependencyInjection;
using LittleMonkeyGene.Samples.Shop;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace LittleMonkeyGene.GraphQL.Tests.Http;

/// <summary>
/// Hosts the sample shop on a private SQLite database in memory, seeded with two tenants' data. The database lives
/// as long as the factory, which holds a connection open to it.
/// </summary>
public sealed class ShopFactory : WebApplicationFactory<Program>
{
    private readonly string _connectionString = $"Data Source=shop-{Guid.NewGuid():N};Mode=Memory;Cache=Shared";
    private readonly SqliteConnection _keepAlive;
    private readonly Action<IServiceCollection>? _services;
    private readonly TestContainer _container;
    private readonly bool _contextFactory;

    private ShopFactory(Action<IServiceCollection>? services, TestContainer container, bool contextFactory)
    {
        _keepAlive = new SqliteConnection(_connectionString);
        _services = services;
        _container = container;
        _contextFactory = contextFactory;
    }

    /// <summary>
    /// Starts the sample on a new seeded database.
    /// </summary>
    /// <param name="services">
    /// Changes the sample's services after its own registrations, for example to add test-only fields to the schema
    /// through the builder a second <c>AddShopContextGraphQL</c> returns.
    /// </param>
    /// <param name="bulkProducts">How many more products to give tenant 1, as <see cref="ShopSeed.Add"/> describes.</param>
    /// <param name="container">The container to build the sample's host on.</param>
    /// <param name="contextFactory">
    /// Whether to register an <see cref="IDbContextFactory{TContext}"/> beside the sample's context, on the same
    /// database.
    /// </param>
    /// <returns>The factory.</returns>
    public static async Task<ShopFactory> StartAsync(
        Action<IServiceCollection>? services = null,
        int bulkProducts = 0,
        TestContainer container = TestContainer.Microsoft,
        bool contextFactory = false)
    {
        var factory = new ShopFactory(services, container, contextFactory);
        await factory._keepAlive.OpenAsync();
        await using var scope = factory.Services.CreateAsyncScope();
        var context = scope.ServiceProvider.GetRequiredService<ShopContext>();
        await context.Database.EnsureCreatedAsync();
        ShopSeed.Add(context, bulkProducts);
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

    protected override IHost CreateHost(IHostBuilder builder)
    {
        if (_container == TestContainer.Autofac)
        {
            builder.UseServiceProviderFactory(new AutofacServiceProviderFactory());
        }

        return base.CreateHost(builder);
    }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder
            .UseSetting("ConnectionStrings:Shop", _connectionString)
            .UseSetting("Logging:LogLevel:Default", "Warning");
        if (_contextFactory)
        {
            builder.ConfigureTestServices(services => services.AddDbContextFactory<ShopContext>(
                options => options.UseSqlite(_connectionString),
                ServiceLifetime.Scoped));
        }

        if (_services is not null)
        {
            builder.ConfigureTestServices(_services);
        }
    }
}
