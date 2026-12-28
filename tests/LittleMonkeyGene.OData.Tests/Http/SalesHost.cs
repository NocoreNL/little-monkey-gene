using System.Collections.Concurrent;
using System.Data.Common;
using LittleMonkeyGene.OData.Tests.Models.Sales;
using LittleMonkeyGene.Testing;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace LittleMonkeyGene.OData.Tests.Http;

/// <summary>
/// A command the database ran, as it was when it ran: the command object itself is reused or disposed afterwards.
/// </summary>
/// <param name="Text">The SQL text.</param>
/// <param name="Parameters">The parameters' names and values.</param>
public sealed record CapturedCommand(string Text, IReadOnlyList<(string Name, object? Value)> Parameters);

/// <summary>
/// A minimal web application on <see cref="TestServer"/> that serves the seeded <see cref="SalesContext"/> over OData,
/// with the hand-written descriptor table, on the provider the test run selects, and keeps every command the requests
/// run.
/// </summary>
public sealed class SalesHost : IAsyncDisposable
{
    private readonly WebApplication _app;
    private readonly CommandCapture _capture;

    private SalesHost(WebApplication app, TestDatabase db, CommandCapture capture, LogCollector logs, string providerName)
    {
        _app = app;
        _capture = capture;
        Database = db;
        Logs = logs;
        ProviderName = providerName;
    }

    public HttpClient Client { get; private set; } = null!;

    /// <summary>
    /// Gets the commands run since the seed, in the order they ran.
    /// </summary>
    public IReadOnlyList<CapturedCommand> Commands => _capture.Commands;

    /// <summary>
    /// Gets the SQL texts of <see cref="Commands"/>.
    /// </summary>
    public IReadOnlyList<string> Sql => [.. Commands.Select(c => c.Text)];

    public LogCollector Logs { get; }

    /// <summary>
    /// Gets the application's services, for reading the database after a request.
    /// </summary>
    public IServiceProvider Services => _app.Services;

    /// <summary>
    /// Gets the database, for tests that run SQL of their own on its connection.
    /// </summary>
    public TestDatabase Database { get; }

    /// <summary>
    /// Gets EF Core's name of the test provider.
    /// </summary>
    public string ProviderName { get; }

    /// <summary>
    /// Starts the host on a freshly seeded database.
    /// </summary>
    /// <param name="options">The OData options, given to <c>MapOData</c>.</param>
    /// <param name="model">Changes to the API model after the fixture's own entities, hooks and navigations.</param>
    /// <param name="operations">The operation table's entries, or <see langword="null"/> for no operation table.</param>
    /// <param name="services">Registers more services, such as the operation classes.</param>
    /// <param name="linesAtRoot">
    /// Whether order lines are readable at the root: <see langword="false"/> (the default) registers
    /// <see cref="LinesOnlyThroughOrdersFilter"/>, which hides them there.
    /// </param>
    /// <param name="orders">Registers hooks of orders, such as steps.</param>
    /// <param name="secondEndpoint">
    /// The options of a second <c>MapOData</c> of the same context under the prefix <c>odata2</c>, or
    /// <see langword="null"/> for the one endpoint.
    /// </param>
    /// <returns>The started host.</returns>
    public static async Task<SalesHost> StartAsync(
        Action<ODataOptions>? options = null,
        Action<ApiModelBuilder>? model = null,
        IReadOnlyList<OperationEntry>? operations = null,
        Action<IServiceCollection>? services = null,
        bool linesAtRoot = false,
        Action<EntityBuilder<Order>>? orders = null,
        Action<ODataOptions>? secondEndpoint = null)
    {
        var db = await TestDatabase.CreateAsync();
        var capture = new CommandCapture();

        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseTestServer();
        var logs = new LogCollector();
        builder.Logging.AddProvider(logs);

        var apiModel = ApiModelBuilder.For<SalesContext>()
            .Entity<Customer>("Customers", _ => { })
            .Entity<Address>("Addresses", a => a.Filter<BerlinAddressFilter>())
            .Entity<Order>("Orders", o => orders?.Invoke(o))
            .Entity<OrderLine>("OrderLines", l =>
            {
                if (!linesAtRoot)
                {
                    l.ScopedFilter<LinesOnlyThroughOrdersFilter>();
                }
            })
            .Entity<Item>("Items", i => i.Filter<HiddenItemFilter>())
            .Entity<Allocation>("Allocations", a => a.Filter<EmptyAllocationFilter>())
            .Entity<Gizmo>("Gizmos", _ => { })
            .Entity<Ticket>("Tickets", _ => { })
            .Entity<Badge>("Badges", _ => { })
            .Entity<Coupon>("Coupons", _ => { })
            .Entity<Stamp>("Stamps", _ => { })
            .Collection<Customer, Order>("Orders", c => c.Orders)
            .Collection<Customer, Address>("Addresses", c => c.Addresses)
            .Collection<Customer, Gizmo>("Gizmos", c => c.Gizmos)
            .Collection<Customer, Ticket>("Tickets", c => c.Tickets)
            .Collection<Customer, Badge>("Badges", c => c.Badges)
            .Collection<Customer, Coupon>("Coupons", c => c.Coupons)
            .Collection<Customer, Stamp>("Stamps", c => c.Stamps)
            .Reference<Coupon, Customer>("Customer", c => c.Customer)
            .Reference<Address, Customer>("Customer", a => a.Customer)
            .Reference<Order, Customer>("Customer", o => o.Customer)
            .Collection<Order, OrderLine>("Lines", o => o.Lines)
            .Reference<OrderLine, Order>("Order", l => l.Order)
            .Reference<OrderLine, Item>("Item", l => l.Item!)
            .Collection<OrderLine, Allocation>("Allocations", l => l.Allocations)
            .Reference<Allocation, OrderLine>("Line", a => a.Line);
        model?.Invoke(apiModel);
        builder.Services.AddTestModel<SalesContext>(apiModel.Build());
        builder.Services.AddDbContext<SalesContext>(o => db.Use(o, sharedConnection: true).AddInterceptors(capture));
        builder.Services.AddScoped<HiddenItemFilter>();
        builder.Services.AddScoped<BerlinAddressFilter>();
        builder.Services.AddScoped<EmptyAllocationFilter>();
        builder.Services.AddScoped<LinesOnlyThroughOrdersFilter>();
        if (operations is not null)
        {
            builder.Services.AddSingleton(new OperationTable<SalesContext>(() => operations));
        }

        services?.Invoke(builder.Services);
        builder.Services.AddOData<SalesContext>(() => SalesOData.Entries);

        var app = builder.Build();
        app.MapOData<SalesContext>("odata", configure: options);
        if (secondEndpoint is not null)
        {
            app.MapOData<SalesContext>("odata2", configure: secondEndpoint);
        }

        string providerName;
        try
        {
            await using (var scope = app.Services.CreateAsyncScope())
            {
                var context = scope.ServiceProvider.GetRequiredService<SalesContext>();
                providerName = context.Database.ProviderName!;
                await context.Database.EnsureCreatedAsync();
                SalesSeed.Add(context);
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

        // The commands of interest are the requests'.
        capture.Clear();
        return new SalesHost(app, db, capture, logs, providerName) { Client = app.GetTestClient() };
    }

    /// <summary>
    /// Reads the database in a scope of its own, past the API, to see what a request left behind.
    /// </summary>
    /// <typeparam name="T">The type of what is read.</typeparam>
    /// <param name="read">The read.</param>
    /// <returns>What was read.</returns>
    public async Task<T> InScopeAsync<T>(Func<SalesContext, Task<T>> read)
    {
        await using var scope = _app.Services.CreateAsyncScope();
        return await read(scope.ServiceProvider.GetRequiredService<SalesContext>());
    }

    public async ValueTask DisposeAsync()
    {
        Client.Dispose();
        await _app.DisposeAsync();
        await Database.DisposeAsync();
    }

    /// <summary>
    /// Takes a snapshot of every command as it is about to run.
    /// </summary>
    private sealed class CommandCapture : DbCommandInterceptor
    {
        private readonly ConcurrentQueue<CapturedCommand> _commands = new();

        public IReadOnlyList<CapturedCommand> Commands => [.. _commands];

        public void Clear() => _commands.Clear();

        public override InterceptionResult<DbDataReader> ReaderExecuting(DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result)
        {
            Capture(command);
            return result;
        }

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command,
            CommandEventData eventData,
            InterceptionResult<DbDataReader> result,
            CancellationToken cancellationToken = default)
        {
            Capture(command);
            return ValueTask.FromResult(result);
        }

        public override InterceptionResult<object> ScalarExecuting(DbCommand command, CommandEventData eventData, InterceptionResult<object> result)
        {
            Capture(command);
            return result;
        }

        public override ValueTask<InterceptionResult<object>> ScalarExecutingAsync(
            DbCommand command,
            CommandEventData eventData,
            InterceptionResult<object> result,
            CancellationToken cancellationToken = default)
        {
            Capture(command);
            return ValueTask.FromResult(result);
        }

        public override InterceptionResult<int> NonQueryExecuting(DbCommand command, CommandEventData eventData, InterceptionResult<int> result)
        {
            Capture(command);
            return result;
        }

        public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(
            DbCommand command,
            CommandEventData eventData,
            InterceptionResult<int> result,
            CancellationToken cancellationToken = default)
        {
            Capture(command);
            return ValueTask.FromResult(result);
        }

        private void Capture(DbCommand command)
            => _commands.Enqueue(new CapturedCommand(
                command.CommandText,
                [.. command.Parameters.Cast<DbParameter>().Select(p => (p.ParameterName, p.Value is DBNull ? null : p.Value))]));
    }
}
