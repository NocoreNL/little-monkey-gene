using System.Globalization;
using Autofac.Extensions.DependencyInjection;
using HotChocolate.Execution.Configuration;
using LittleMonkeyGene.Samples.Shop;
using LittleMonkeyGene.Samples.Tenancy;
using LittleMonkeyGene.Testing;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;

namespace LittleMonkeyGene.GraphQL.Tests.Http;

/// <summary>
/// A host built like the sample's <c>Program</c>, with the sample's hooks and data, that a test can change where the
/// sample cannot: extra hooks on the sample's entity types, adapter options, a context factory, the caller values
/// callback left out, and the schema builder.
/// </summary>
public sealed class GraphQLTestHost : IAsyncDisposable
{
    private readonly WebApplication _app;
    private readonly TestDatabase _db;

    private readonly List<string> _commands;

    private GraphQLTestHost(WebApplication app, TestDatabase db, LogCollector logs, List<string> commands)
    {
        _app = app;
        _db = db;
        Logs = logs;
        _commands = commands;
    }

    /// <summary>
    /// Gets the warnings and errors the host logged.
    /// </summary>
    public LogCollector Logs { get; }

    /// <summary>
    /// Gets the SQL commands the host ran after seeding, in order.
    /// </summary>
    public IReadOnlyList<string> Commands
    {
        get
        {
            lock (_commands)
            {
                return [.. _commands];
            }
        }
    }

    /// <summary>
    /// Gets the host's services.
    /// </summary>
    public IServiceProvider Services => _app.Services;

    /// <summary>
    /// Starts a host on a new seeded database of the provider the test run selects.
    /// </summary>
    /// <param name="categories">Adds hooks to <see cref="Category"/>, after the sample's.</param>
    /// <param name="products">Adds hooks to <see cref="Product"/>, after the sample's.</param>
    /// <param name="stockLevels">Adds hooks to <see cref="StockLevel"/>, after the sample's.</param>
    /// <param name="services">Registers the test's own services, such as its hooks.</param>
    /// <param name="options">Changes the adapter's options.</param>
    /// <param name="schema">Changes the schema through the builder the registration returns.</param>
    /// <param name="factory">Whether to register an <see cref="IDbContextFactory{TContext}"/>.</param>
    /// <param name="tenantCallback">Whether to map the endpoint with the sample's <c>X-Tenant</c> callback.</param>
    /// <param name="container">The container to build the host on.</param>
    /// <param name="model">Adds to the hook table, such as the test's own operations, after the sample's.</param>
    /// <param name="operations">Entries of the test's own operations, added to the sample's operation table.</param>
    /// <param name="database">Changes the options of the host's contexts, after the test database's own.</param>
    /// <param name="environment">The host environment to run in, or <see langword="null"/> for the builder's default.</param>
    /// <param name="introspection">Whether to switch introspection on for the tests; <see langword="false"/> keeps Hot Chocolate's default.</param>
    /// <returns>The started host.</returns>
    public static async Task<GraphQLTestHost> StartAsync(
        Action<EntityBuilder<Category>>? categories = null,
        Action<EntityBuilder<Product>>? products = null,
        Action<EntityBuilder<StockLevel>>? stockLevels = null,
        Action<IServiceCollection>? services = null,
        Action<GraphQLOptions>? options = null,
        Action<IRequestExecutorBuilder>? schema = null,
        bool factory = false,
        bool tenantCallback = true,
        TestContainer container = TestContainer.Microsoft,
        Action<ApiModelBuilder>? model = null,
        IReadOnlyList<OperationEntry>? operations = null,
        Action<DbContextOptionsBuilder>? database = null,
        string? environment = null,
        bool introspection = true)
    {
        // Every context opens its own connection from the connection string, so contexts from a factory can run side
        // by side.
        var db = await TestDatabase.CreateAsync();

        var builder = WebApplication.CreateSlimBuilder(new WebApplicationOptions { EnvironmentName = environment });
        builder.WebHost.UseTestServer();
        if (container == TestContainer.Autofac)
        {
            builder.Host.UseServiceProviderFactory(new AutofacServiceProviderFactory());
        }

        builder.Logging.SetMinimumLevel(LogLevel.Warning);
        var logs = new LogCollector();
        builder.Logging.AddProvider(logs);

        // The sample's hook table, as its generator writes it, with the test's hooks added;
        // registered before AddShopContextApi, whose TryAdd then keeps it. Of the sample's ConfigureApi only the
        // hidden audit trail is kept: stock levels stay a top-level set with their way back to the product, so that
        // the tests reach the adapter's composite-key lookups and stock-level writes, which the sample's
        // configuration takes away.
        builder.Services.AddSingleton(new ApiModelBuilder()
            .Entity<Category>("Categories", entity =>
            {
                entity.Filter<ArchivedCategoryFilter>();
                categories?.Invoke(entity);
            })
            .Entity<Product>("Products", entity =>
            {
                entity
                    .Validate<PriceValidator>()
                    .Authorize<ProductAuthorizer>()
                    .Filter<RetiredHiddenFilter>()
                    .BaseValidate<ITenantOwned, TenantCheck>()
                    .BaseFilter<ITenantOwned, TenantFilter>()
                    .BaseBeforeInsert<ITenantOwned, TenantStamp>()
                    .BeforeUpdate<DiscontinuedOnlyThroughAction>()
                    .AfterUpdate<ProductAudit>();
                products?.Invoke(entity);
            })
            .Entity<StockLevel>("StockLevels", entity =>
            {
                entity.Validate<StockLevelProductCheck>();
                stockLevels?.Invoke(entity);
            })
            .Entity<Supplier>("Suppliers", entity => entity
                .Source<SupplierSource>()
                .BaseValidate<ITenantOwned, TenantCheck>()
                .BaseFilter<ITenantOwned, TenantFilter>()
                .BaseBeforeInsert<ITenantOwned, TenantStamp>())
            .Entity<AuditEntry>("AuditEntries", _ => { })
            .Collection<Category, Product>("Products", parent => parent.Products)
            .Reference<Product, Category>("Category", parent => parent.Category)
            .Reference<Product, Product>("ReplacedBy", parent => parent.ReplacedBy!)
            .Collection<Product, StockLevel>("StockLevels", parent => parent.StockLevels)
            .Reference<StockLevel, Product>("Product", parent => parent.Product)
            .CallerContext<Tenant, TenantContext>()
            .CollectionAction<ArchiveDiscontinued, Product, NoArgs, int>("ArchiveDiscontinued", static op => op.ResultCheckedAtCompileTime().Authorize<ArchiveDiscontinuedAuthorizer>())
            .AsyncBoundFunction<CategorySummary, Category, NoArgs, CategoryStats>("CategorySummary", static op => op.ResultCheckedAtCompileTime())
            .Function<CheapProducts, CheapProductsArgs, IQueryable<Product>>("CheapProducts", static op => op.ResultCheckedAtCompileTime())
            .BoundAction<Discontinue, Product, DiscontinueArgs, Product>("Discontinue", static op => op.ResultCheckedAtCompileTime().Authorize<DiscontinueAuthorizer>())
            .Function<PriceCount, PriceCountArgs, int>("PriceCount", static op => op.ResultCheckedAtCompileTime())
            .Action<RestockAll, RestockArgs, NoResult>("RestockAll", static op => op.ResultCheckedAtCompileTime())
            .Configure(static record => new ApiConfiguration<ShopContext>(record).Hide(db => db.AuditEntries))
            .Apply(model));
        var commands = new List<string>();
        void Database(DbContextOptionsBuilder o)
        {
            db.Use(o).LogTo(
                message =>
                {
                    lock (commands)
                    {
                        commands.Add(message);
                    }
                },
                [RelationalEventId.CommandExecuted]);
            database?.Invoke(o);
        }

        builder.Services.AddDbContext<ShopContext>(Database);
        if (factory)
        {
            builder.Services.AddDbContextFactory<ShopContext>(Database, ServiceLifetime.Scoped);
        }

        builder.Services.AddScoped<CurrentTenant>();
        builder.Services.AddShopContextApi();
        if (operations is not null)
        {
            // The generated table, with the test's operations after the sample's.
            var generated = (OperationTable<ShopContext>)builder.Services
                .Single(d => d.ServiceType == typeof(OperationTable<ShopContext>)).ImplementationInstance!;
            builder.Services.Replace(ServiceDescriptor.Singleton(new OperationTable<ShopContext>(() => [.. generated.Entries, .. operations])));
        }

        var graphQL = builder.Services.AddShopContextGraphQL(options);
        if (introspection)
        {
            graphQL.DisableIntrospection(false);
        }

        schema?.Invoke(graphQL);
        services?.Invoke(builder.Services);
        builder.Services
            .AddAuthentication(HeaderAuthenticationHandler.SchemeName)
            .AddScheme<AuthenticationSchemeOptions, HeaderAuthenticationHandler>(HeaderAuthenticationHandler.SchemeName, null);

        var app = builder.Build();
        app.UseAuthentication();
        if (tenantCallback)
        {
            app.MapGraphQLApi<ShopContext>("graphql", static (http, values) =>
            {
                if (http.Request.Headers.TryGetValue("X-Tenant", out var tenant))
                {
                    values.Add(new Tenant(
                        int.TryParse(tenant, NumberStyles.None, CultureInfo.InvariantCulture, out var id) && id > 0
                            ? id
                            : throw new GraphQLBadRequestException("X-Tenant must be a positive number.")));
                }
            });
        }
        else
        {
            app.MapGraphQLApi<ShopContext>("graphql");
        }

        try
        {
            await using (var scope = app.Services.CreateAsyncScope())
            {
                var context = scope.ServiceProvider.GetRequiredService<ShopContext>();
                await ShopDatabase.EnsureCreatedAsync(context);
                ShopSeed.Add(context, bulkProducts: 0);
                await context.SaveChangesAsync();
                await db.ResetKeySequencesAsync(context);
            }

            lock (commands)
            {
                commands.Clear();
            }

            await app.StartAsync();
        }
        catch
        {
            await app.DisposeAsync();
            await db.DisposeAsync();
            throw;
        }

        return new GraphQLTestHost(app, db, logs, commands);
    }

    /// <summary>
    /// Creates a client that sends <c>X-User</c> and <c>X-Tenant</c> when they are given.
    /// </summary>
    /// <param name="user">The user's name, or <see langword="null"/> for an anonymous client.</param>
    /// <param name="tenant">The tenant header's value, or <see langword="null"/> for none.</param>
    /// <returns>The client.</returns>
    public HttpClient Client(string? user = "alice", string? tenant = "1")
    {
        var client = _app.GetTestClient();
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

    public async ValueTask DisposeAsync()
    {
        await _app.DisposeAsync();
        await _db.DisposeAsync();
    }
}

/// <summary>
/// Collects what a host logs.
/// </summary>
public sealed class LogCollector : ILoggerProvider
{
    private readonly List<(string Category, LogLevel Level, string Message, Exception? Exception)> _entries = [];

    /// <summary>
    /// Gets the entries logged so far.
    /// </summary>
    public IReadOnlyList<(string Category, LogLevel Level, string Message, Exception? Exception)> Entries
    {
        get
        {
            lock (_entries)
            {
                return [.. _entries];
            }
        }
    }

    public ILogger CreateLogger(string categoryName) => new Logger(this, categoryName);

    public void Dispose()
    {
    }

    private sealed class Logger(LogCollector owner, string category) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull
            => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            lock (owner._entries)
            {
                owner._entries.Add((category, logLevel, formatter(state, exception), exception));
            }
        }
    }
}

/// <summary>
/// Adds to a hook table and builds it.
/// </summary>
internal static class ApiModelBuilderExtensions
{
    /// <summary>
    /// Applies the test's additions, if any, and builds the table.
    /// </summary>
    /// <param name="builder">The builder.</param>
    /// <param name="model">The additions, or <see langword="null"/>.</param>
    /// <returns>The table.</returns>
    public static ApiModel Apply(this ApiModelBuilder builder, Action<ApiModelBuilder>? model)
    {
        model?.Invoke(builder);
        return builder.Build();
    }
}
