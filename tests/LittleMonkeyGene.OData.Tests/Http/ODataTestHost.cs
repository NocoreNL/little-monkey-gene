using System.Collections.Concurrent;
using System.Security.Claims;
using System.Text.Encodings.Web;
using LittleMonkeyGene.OData.Tests.Models;
using LittleMonkeyGene.Testing;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace LittleMonkeyGene.OData.Tests.Http;

public sealed record Tenant(int Id);

public sealed class CurrentTenant
{
    public int? Id { get; set; }
}

public sealed class TenantContext(CurrentTenant current) : ICallerContext<Tenant>
{
    public ValueTask Apply(Tenant value, CancellationToken cancellationToken)
    {
        current.Id = value.Id;
        return ValueTask.CompletedTask;
    }
}

public sealed class HiddenCategoryFilter : IFilter<Category>
{
    public System.Linq.Expressions.Expression<Func<Category, bool>> Filter(ReadContext context) => c => c.Name != "Hidden";
}

/// <summary>
/// Fails every read of products. Read filters do not run on inserts, so an insert commits and only the read back
/// after it fails, standing in for a database or hook fault that happens after the commit.
/// </summary>
public sealed class FailingProductFilter : IFilter<Product>
{
    public System.Linq.Expressions.Expression<Func<Product, bool>> Filter(ReadContext context)
        => throw new InvalidOperationException("The read failed.");
}

/// <summary>
/// Remembers, for the whole application, that an update of a product has committed.
/// </summary>
public sealed class ProductUpdateCommitted
{
    public bool Committed { get; set; }
}

/// <summary>
/// Marks <see cref="ProductUpdateCommitted"/> after every committed update of a product.
/// </summary>
public sealed class MarkProductUpdateCommitted(ProductUpdateCommitted committed) : IAfterUpdateCommitted<Product>
{
    public ValueTask AfterUpdateCommitted(Product item, WriteContext<Product> context)
    {
        committed.Committed = true;
        return ValueTask.CompletedTask;
    }
}

/// <summary>
/// Fails every read of products once an update of one has committed: the update finds its product, and only the read
/// back after the commit fails, standing in for a database or hook fault that happens after the commit.
/// </summary>
public sealed class FailingAfterUpdateProductFilter(ProductUpdateCommitted committed) : IFilter<Product>
{
    public System.Linq.Expressions.Expression<Func<Product, bool>> Filter(ReadContext context)
        => committed.Committed ? throw new InvalidOperationException("The read failed.") : p => true;
}

/// <summary>
/// Fails after every committed insert of a product, standing in for a side effect (a message, a mail) that fails.
/// </summary>
public sealed class ThrowingAfterCommit : IAfterInsertCommitted<Product>
{
    public ValueTask AfterInsertCommitted(Product item, WriteContext<Product> context)
        => throw new InvalidOperationException("The side effect failed.");
}

public sealed class SeenUser
{
    public ClaimsPrincipal? User { get; set; }
}

public sealed class UserContext(SeenUser seen) : ICallerContext<ClaimsPrincipal>
{
    public ValueTask Apply(ClaimsPrincipal value, CancellationToken cancellationToken)
    {
        seen.User = value;
        return ValueTask.CompletedTask;
    }
}

/// <summary>
/// A minimal web application on <see cref="TestServer"/> that serves <see cref="ShopContext"/> over OData, with the
/// hand-written descriptor table, on the provider the test run selects.
/// </summary>
public sealed class ODataTestHost : IAsyncDisposable
{
    private readonly WebApplication _app;
    private readonly TestDatabase _db;

    private ODataTestHost(WebApplication app, TestDatabase db, LogCollector logs)
    {
        _app = app;
        _db = db;
        Logs = logs;
    }

    public HttpClient Client { get; private set; } = null!;

    public LogCollector Logs { get; }

    /// <summary>
    /// Gets the application's services, for seeding.
    /// </summary>
    public IServiceProvider Services => _app.Services;

    /// <summary>
    /// Gets the tenant held by the request scope of the last request, read after the endpoint ran.
    /// </summary>
    public int? LastTenant { get; private set; }

    /// <summary>
    /// Gets the user the caller context classes saw in the last request, when <see cref="UserContext"/> is registered.
    /// </summary>
    public ClaimsPrincipal? LastUser { get; private set; }

    public async ValueTask DisposeAsync()
    {
        Client.Dispose();
        await _app.DisposeAsync();
        await _db.DisposeAsync();
    }

    internal static async Task<ODataTestHost> StartAsync(
        Action<ApiModelBuilder>? model = null,
        Action<HttpContext, CallerValues<ShopContext>>? values = null,
        Action<ODataOptions>? configure = null,
        bool requireAuthorization = false,
        Action<EntityBuilder<Category>>? categories = null,
        IReadOnlyList<EntitySetEntry>? entries = null,
        Action<EntityBuilder<Product>>? products = null,
        IReadOnlyList<OperationEntry>? operations = null,
        Action<IServiceCollection>? services = null,
        string prefix = "odata",
        Action<WebApplication>? endpoints = null,
        string? pathBase = null,
        Action<WebApplication>? pipeline = null)
    {
        var db = await TestDatabase.CreateAsync();

        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseTestServer();
        var logs = new LogCollector();
        builder.Logging.AddProvider(logs);

        var apiModel = new ApiModelBuilder()
            .Entity<Category>("Categories", c => categories?.Invoke(c))
            .Entity<Product>("Products", p => products?.Invoke(p));
        model?.Invoke(apiModel);
        builder.Services.AddSingleton(apiModel.Build());
        builder.Services.AddDbContext<ShopContext>(o => db.Use(o, sharedConnection: true));
        builder.Services.AddScoped<CurrentTenant>();
        builder.Services.AddScoped<TenantContext>();
        builder.Services.AddScoped<SeenUser>();
        builder.Services.AddScoped<UserContext>();
        builder.Services.AddScoped<HiddenCategoryFilter>();
        builder.Services.AddScoped<FailingProductFilter>();
        builder.Services.AddScoped<ThrowingAfterCommit>();
        builder.Services.AddSingleton<ProductUpdateCommitted>();
        builder.Services.AddScoped<MarkProductUpdateCommitted>();
        builder.Services.AddScoped<FailingAfterUpdateProductFilter>();
        if (operations is not null)
        {
            builder.Services.AddSingleton(new OperationTable<ShopContext>(() => operations));
        }

        services?.Invoke(builder.Services);
        builder.Services.AddOData<ShopContext>(() => entries ?? ShopOData.Entries);
        if (requireAuthorization)
        {
            builder.Services.AddAuthentication("Test").AddScheme<AuthenticationSchemeOptions, NoUserHandler>("Test", null);
            builder.Services.AddAuthorization();
        }

        var app = builder.Build();
        var host = new ODataTestHost(app, db, logs);
        pipeline?.Invoke(app);
        if (pathBase is not null)
        {
            // Routing has to follow the path base, or it matches the path before the base is taken off.
            app.UsePathBase(pathBase);
            app.UseRouting();
        }

        app.Use(async (http, next) =>
        {
            await next(http);
            host.LastTenant = http.RequestServices.GetRequiredService<CurrentTenant>().Id;
            host.LastUser = http.RequestServices.GetRequiredService<SeenUser>().User;
        });
        if (requireAuthorization)
        {
            app.UseAuthentication();
            app.UseAuthorization();
        }

        var group = app.MapOData<ShopContext>(prefix, values, configure);
        endpoints?.Invoke(app);
        if (requireAuthorization)
        {
            group.RequireAuthorization();
        }

        try
        {
            await using (var scope = app.Services.CreateAsyncScope())
            {
                await scope.ServiceProvider.GetRequiredService<ShopContext>().Database.EnsureCreatedAsync();
            }

            await app.StartAsync();
        }
        catch
        {
            await app.DisposeAsync();
            await db.DisposeAsync();
            throw;
        }

        host.Client = app.GetTestClient();
        return host;
    }

    private sealed class NoUserHandler(IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder)
        : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
    {
        protected override Task<AuthenticateResult> HandleAuthenticateAsync() => Task.FromResult(AuthenticateResult.NoResult());
    }
}

public sealed record LogEntry(string Category, LogLevel Level, string Message, Exception? Exception, EventId EventId = default);

public sealed class LogCollector : ILoggerProvider
{
    private readonly ConcurrentQueue<LogEntry> _entries = new();

    public IReadOnlyList<LogEntry> Entries => [.. _entries];

    public ILogger CreateLogger(string categoryName) => new Logger(categoryName, _entries);

    public void Dispose()
    {
    }

    private sealed class Logger(string category, ConcurrentQueue<LogEntry> entries) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull
            => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
            => entries.Enqueue(new LogEntry(category, logLevel, formatter(state, exception), exception, eventId));
    }
}
