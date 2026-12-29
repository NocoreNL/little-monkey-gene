using System.Globalization;
using System.Security.Claims;
using Autofac.Extensions.DependencyInjection;
using LittleMonkeyGene.MultiContext.Tests.Purchasing;
using LittleMonkeyGene.MultiContext.Tests.Shared;
using LittleMonkeyGene.MultiContext.Tests.Store;
using LittleMonkeyGene.Testing;
using LittleMonkeyGene.Testing.Hosting;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace LittleMonkeyGene.MultiContext.Tests;

/// <summary>
/// One web application on <see cref="TestServer"/> that serves two contexts, <see cref="StoreContext"/> and
/// <see cref="PurchasingContext"/>, each on a database of its own of the provider the test run selects (or, when asked,
/// purchasing on an in-memory SQLite database whatever the provider): OData at
/// <c>/store/odata</c> and <c>/purchasing/odata</c> (EDM namespace <c>Contoso.Purchasing</c>), GraphQL at
/// <c>/store/graphql</c> and <c>/purchasing/graphql</c>, and <see cref="IApi{TContext}"/> of each. The user comes from
/// <c>X-User</c>, the tenant from <c>X-Tenant</c> and, for purchasing only, the buyer from <c>X-Buyer</c>.
/// </summary>
/// <remarks>
/// Both databases hold the same suppliers: <see cref="AcmeId"/> and <see cref="BoltId"/> in tenant 1, <see cref="CogsId"/>
/// in tenant 2. The store has a saw and a hammer in tenant 1 and an anvil in tenant 2; purchasing has two orders in
/// tenant 1, the larger one first by id.
/// </remarks>
internal sealed class TwoContextHost : IAsyncDisposable
{
    /// <summary>The header that names the user.</summary>
    public const string UserHeader = "X-User";

    /// <summary>The header that names the tenant.</summary>
    public const string TenantHeader = "X-Tenant";

    /// <summary>The header that names the buyer; only the purchasing endpoints read it.</summary>
    public const string BuyerHeader = "X-Buyer";

    /// <summary>The buyer the clients send by default.</summary>
    public const string DefaultBuyer = "b";

    /// <summary>The supplier ACME, tenant 1.</summary>
    public const int AcmeId = 1;

    /// <summary>The supplier Bolt and Co, tenant 1.</summary>
    public const int BoltId = 2;

    /// <summary>The supplier Cogs, tenant 2.</summary>
    public const int CogsId = 3;

    /// <summary>The saw, tenant 1, from ACME.</summary>
    public const int SawId = 1;

    /// <summary>The hammer, tenant 1, from Bolt and Co.</summary>
    public const int HammerId = 2;

    /// <summary>The anvil, tenant 2, from Cogs.</summary>
    public const int AnvilId = 3;

    /// <summary>The order of 30 from ACME, tenant 1.</summary>
    public const int LargeOrderId = 1;

    /// <summary>The order of 10 from Bolt and Co, tenant 1.</summary>
    public const int SmallOrderId = 2;

    private readonly WebApplication _app;
    private readonly TestDatabase _storeDb;
    private readonly PurchasingDatabase _purchasingDb;

    private TwoContextHost(WebApplication app, TestDatabase storeDb, PurchasingDatabase purchasingDb, LogCollector logs)
    {
        _app = app;
        _storeDb = storeDb;
        _purchasingDb = purchasingDb;
        Logs = logs;
    }

    /// <summary>Gets the user of in-process calls; HTTP clients send the same name.</summary>
    public static ClaimsPrincipal Alice { get; } = new(new ClaimsIdentity([new Claim(ClaimTypes.Name, "alice")], "test"));

    /// <summary>Gets the application's root service provider.</summary>
    public IServiceProvider Services => _app.Services;

    /// <summary>Gets what the application logged.</summary>
    public LogCollector Logs { get; }

    /// <summary>
    /// Starts the host on two new seeded databases.
    /// </summary>
    /// <param name="container">The container to build the host on.</param>
    /// <param name="services">Changes the services after the host's own registrations.</param>
    /// <param name="storeValues">
    /// The caller values of the store's endpoints, or <see langword="null"/> for the tenant from <c>X-Tenant</c>.
    /// </param>
    /// <param name="purchasingValues">
    /// The caller values of the purchasing endpoints, or <see langword="null"/> for the tenant from <c>X-Tenant</c> and
    /// the buyer from <c>X-Buyer</c>, when present.
    /// </param>
    /// <param name="minimumLevel">
    /// The lowest level the host logs, and so the lowest <see cref="Logs"/> collects; <see cref="LogLevel.Information"/>
    /// takes in the adapters' information messages, such as how each endpoint limits nested collections.
    /// </param>
    /// <param name="purchasingOnSqlite">
    /// Whether purchasing runs on an in-memory SQLite database of its own, kept open for the host's life, rather than on
    /// a database of the run's provider; the store always runs on the run's provider.
    /// </param>
    /// <param name="storeOptions">Changes the store's context options after the database is set, or <see langword="null"/>.</param>
    /// <param name="purchasingOptions">
    /// Changes the purchasing context's options after the database is set, or <see langword="null"/>.
    /// </param>
    /// <returns>The started host.</returns>
    public static async Task<TwoContextHost> StartAsync(
        TestContainer container = TestContainer.Microsoft,
        Action<IServiceCollection>? services = null,
        Action<HttpContext, CallerValues<StoreContext>>? storeValues = null,
        Action<HttpContext, CallerValues<PurchasingContext>>? purchasingValues = null,
        LogLevel minimumLevel = LogLevel.Warning,
        bool purchasingOnSqlite = false,
        Action<DbContextOptionsBuilder>? storeOptions = null,
        Action<DbContextOptionsBuilder>? purchasingOptions = null)
    {
        var storeDb = await TestDatabase.CreateAsync();
        PurchasingDatabase? purchasingDb = null;
        WebApplication? app = null;
        try
        {
            purchasingDb = await PurchasingDatabase.CreateAsync(purchasingOnSqlite);

            var builder = WebApplication.CreateSlimBuilder();
            builder.WebHost.UseTestServer();
            if (container == TestContainer.Autofac)
            {
                builder.Host.UseServiceProviderFactory(new AutofacServiceProviderFactory());
            }

            builder.Logging.SetMinimumLevel(minimumLevel);
            var logs = new LogCollector();
            builder.Logging.AddProvider(logs);

            builder.Services.AddDbContext<StoreContext>(o =>
            {
                storeDb.Use(o);
                storeOptions?.Invoke(o);
            });
            builder.Services.AddDbContext<PurchasingContext>(o =>
            {
                purchasingDb.Use(o);
                purchasingOptions?.Invoke(o);
            });
            builder.Services.AddScoped<CurrentTenant>();
            builder.Services.AddScoped<CurrentBuyer>();
            builder.Services.AddSingleton<AuditTrail>();
            builder.Services.AddStoreContextOData();
            builder.Services.AddStoreContextGraphQL().DisableIntrospection(false);
            builder.Services.AddPurchasingContextOData();
            builder.Services.AddPurchasingContextGraphQL().DisableIntrospection(false);
            services?.Invoke(builder.Services);

            app = builder.Build();

            // Stands in for authentication, as the Shop sample's header scheme does: the user is whoever X-User names.
            app.Use((http, next) =>
            {
                if (http.Request.Headers.TryGetValue(UserHeader, out var user) && !string.IsNullOrEmpty(user))
                {
                    http.User = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.Name, user.ToString())], "test"));
                }

                return next(http);
            });

            app.MapOData<StoreContext>("store/odata", storeValues ?? AddTenant);
            app.MapOData<PurchasingContext>("purchasing/odata", purchasingValues ?? AddTenantAndBuyer, static o => o.Namespace = "Contoso.Purchasing");
            app.MapGraphQLApi<StoreContext>("store/graphql", storeValues ?? AddTenant);
            app.MapGraphQLApi<PurchasingContext>("purchasing/graphql", purchasingValues ?? AddTenantAndBuyer);

            await SeedAsync(app.Services, storeDb, purchasingDb);
            await app.StartAsync();
            return new TwoContextHost(app, storeDb, purchasingDb, logs);
        }
        catch
        {
            if (app is not null)
            {
                await app.DisposeAsync();
            }

            if (purchasingDb is not null)
            {
                await purchasingDb.DisposeAsync();
            }

            await storeDb.DisposeAsync();
            throw;
        }
    }

    /// <summary>
    /// Creates a client of the host that sends <c>X-User: alice</c>, the tenant and the buyer.
    /// </summary>
    /// <param name="tenant">The <c>X-Tenant</c> header's value.</param>
    /// <param name="buyer">The <c>X-Buyer</c> header's value, or <see langword="null"/> to send none.</param>
    /// <returns>The client.</returns>
    public HttpClient Client(string tenant = "1", string? buyer = DefaultBuyer)
    {
        var client = _app.GetTestClient();
        client.DefaultRequestHeaders.Add(UserHeader, "alice");
        client.DefaultRequestHeaders.Add(TenantHeader, tenant);
        if (buyer is not null)
        {
            client.DefaultRequestHeaders.Add(BuyerHeader, buyer);
        }

        return client;
    }

    /// <summary>
    /// Creates a client of one of the host's GraphQL endpoints.
    /// </summary>
    /// <param name="path">The endpoint's path, <c>/store/graphql</c> or <c>/purchasing/graphql</c>.</param>
    /// <param name="tenant">The <c>X-Tenant</c> header's value.</param>
    /// <param name="buyer">The <c>X-Buyer</c> header's value, or <see langword="null"/> to send none.</param>
    /// <returns>The endpoint's client.</returns>
    public GraphQLEndpoint GraphQL(string path, string tenant = "1", string? buyer = DefaultBuyer) => new(Client(tenant, buyer), path);

    /// <summary>
    /// Creates a context on the store's database outside the application: no hooks, no filters, none of the options the
    /// test passed to <see cref="StartAsync"/>.
    /// </summary>
    /// <returns>The context; the caller disposes of it.</returns>
    public StoreContext RawStore() => new(_storeDb.Use(new DbContextOptionsBuilder<StoreContext>()).Options);

    /// <summary>
    /// Creates a context on the purchasing database outside the application: no hooks, no filters, none of the options
    /// the test passed to <see cref="StartAsync"/>.
    /// </summary>
    /// <returns>The context; the caller disposes of it.</returns>
    public PurchasingContext RawPurchasing()
    {
        var builder = new DbContextOptionsBuilder<PurchasingContext>();
        _purchasingDb.Use(builder);
        return new(builder.Options);
    }

    public async ValueTask DisposeAsync()
    {
        await _app.DisposeAsync();
        await _purchasingDb.DisposeAsync();
        await _storeDb.DisposeAsync();
    }

    // The default caller values: the tenant X-Tenant names, through the Add(Tenant) generated for each context, and for
    // purchasing the buyer X-Buyer names, through the Add(Buyer) generated for purchasing only.
    private static void AddTenant(HttpContext http, CallerValues<StoreContext> values)
    {
        if (TenantOf(http) is { } tenant)
        {
            values.Add(tenant);
        }
    }

    private static void AddTenant(HttpContext http, CallerValues<PurchasingContext> values)
    {
        if (TenantOf(http) is { } tenant)
        {
            values.Add(tenant);
        }
    }

    private static void AddTenantAndBuyer(HttpContext http, CallerValues<PurchasingContext> values)
    {
        AddTenant(http, values);
        if (http.Request.Headers.TryGetValue(BuyerHeader, out var buyer) && !string.IsNullOrEmpty(buyer))
        {
            values.Add(new Buyer(buyer.ToString()));
        }
    }

    private static Tenant? TenantOf(HttpContext http)
        => http.Request.Headers.TryGetValue(TenantHeader, out var tenant)
            ? new Tenant(int.Parse(tenant.ToString(), NumberStyles.None, CultureInfo.InvariantCulture))
            : null;

    private static async Task SeedAsync(IServiceProvider services, TestDatabase storeDb, PurchasingDatabase purchasingDb)
    {
        await using var scope = services.CreateAsyncScope();

        var store = scope.ServiceProvider.GetRequiredService<StoreContext>();
        await store.Database.EnsureCreatedAsync();
        store.Suppliers.AddRange(Suppliers());
        store.Products.AddRange(
            new Product { Id = SawId, Name = "Saw", Price = 20m, SupplierId = AcmeId, TenantId = 1 },
            new Product { Id = HammerId, Name = "Hammer", Price = 15m, SupplierId = BoltId, TenantId = 1 },
            new Product { Id = AnvilId, Name = "Anvil", Price = 50m, SupplierId = CogsId, TenantId = 2 });
        await store.SaveChangesAsync();
        await storeDb.ResetKeySequencesAsync(store);

        var purchasing = scope.ServiceProvider.GetRequiredService<PurchasingContext>();
        await purchasing.Database.EnsureCreatedAsync();
        purchasing.Suppliers.AddRange(Suppliers());
        purchasing.PurchaseOrders.AddRange(
            new PurchaseOrder { Id = LargeOrderId, SupplierId = AcmeId, Quantity = 30, TenantId = 1 },
            new PurchaseOrder { Id = SmallOrderId, SupplierId = BoltId, Quantity = 10, TenantId = 1 });
        await purchasing.SaveChangesAsync();
        await purchasingDb.ResetKeySequencesAsync(purchasing);
    }

    private static Supplier[] Suppliers() =>
    [
        new() { Id = AcmeId, Code = "ACME", Name = "ACME", TenantId = 1 },
        new() { Id = BoltId, Code = "BOLT", Name = "Bolt and Co", TenantId = 1 },
        new() { Id = CogsId, Code = "COGS", Name = "Cogs", TenantId = 2 },
    ];

    /// <summary>
    /// The purchasing database: a <see cref="TestDatabase"/> of the run's provider, or an in-memory SQLite database on one
    /// connection that stays open until disposal.
    /// </summary>
    private sealed class PurchasingDatabase : IAsyncDisposable
    {
        private readonly TestDatabase? _database;
        private readonly SqliteConnection? _sqlite;

        private PurchasingDatabase(TestDatabase? database, SqliteConnection? sqlite)
        {
            _database = database;
            _sqlite = sqlite;
        }

        /// <summary>Creates the database.</summary>
        /// <param name="sqlite">Whether it is an in-memory SQLite database rather than one of the run's provider.</param>
        /// <returns>The database.</returns>
        public static async Task<PurchasingDatabase> CreateAsync(bool sqlite)
        {
            if (!sqlite)
            {
                return new(await TestDatabase.CreateAsync(), null);
            }

            var connection = new SqliteConnection("Data Source=:memory:");
            await connection.OpenAsync();
            return new(null, connection);
        }

        /// <summary>Configures a context to use this database.</summary>
        /// <param name="builder">The options builder.</param>
        /// <returns>The builder.</returns>
        public DbContextOptionsBuilder Use(DbContextOptionsBuilder builder)
            => _sqlite is not null ? builder.UseSqlite(_sqlite) : _database!.Use(builder);

        /// <summary>Restarts the key sequences after the seed; SQLite needs nothing.</summary>
        /// <param name="context">A context on this database.</param>
        /// <returns>A task that completes when the sequences are reset.</returns>
        public Task ResetKeySequencesAsync(DbContext context)
            => _database is null ? Task.CompletedTask : _database.ResetKeySequencesAsync(context);

        public async ValueTask DisposeAsync()
        {
            if (_sqlite is not null)
            {
                await _sqlite.DisposeAsync();
            }

            if (_database is not null)
            {
                await _database.DisposeAsync();
            }
        }
    }
}

/// <summary>
/// A client of one GraphQL endpoint of <see cref="TwoContextHost"/>.
/// </summary>
/// <param name="client">The HTTP client, with the user and tenant headers set.</param>
/// <param name="path">The endpoint's path.</param>
internal sealed class GraphQLEndpoint(HttpClient client, string path) : IDisposable
{
    /// <summary>
    /// Posts a query to the endpoint and reads the answer.
    /// </summary>
    /// <param name="query">The GraphQL document.</param>
    /// <param name="variables">The variables, or <see langword="null"/> for none.</param>
    /// <returns>The status, <c>data</c> and <c>errors</c>.</returns>
    public Task<GraphQLResponse> QueryAsync(string query, object? variables = null)
        => client.QueryAtAsync(path, query, variables, TestContext.Current.CancellationToken);

    public void Dispose() => client.Dispose();
}
