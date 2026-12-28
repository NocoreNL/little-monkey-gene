using System.Collections.Concurrent;
using System.Data.Common;
using System.Net;
using LittleMonkeyGene.MultiContext.Tests.Purchasing;
using LittleMonkeyGene.MultiContext.Tests.Shared;
using LittleMonkeyGene.MultiContext.Tests.Store;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;

namespace LittleMonkeyGene.MultiContext.Tests;

/// <summary>
/// Two contexts on two databases: the store on the provider of the run (SQLite, SQL Server or PostgreSQL), purchasing
/// always on an in-memory SQLite database of its own. Each context's writes start, commit or roll back a transaction on
/// its own database only, which an interceptor per context records.
/// </summary>
public sealed class RealDatabaseTests
{
    private const string Started = "started";
    private const string Committed = "committed";
    private const string RolledBack = "rolled back";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Each_context_commits_its_writes_in_its_own_transaction()
    {
        var recorder = new TransactionRecorder();
        await using var host = await StartAsync(recorder);

        var store = await InsertIntoStoreAsync(host, "Store Only");
        var purchasing = await InsertIntoPurchasingAsync(host, "Purchasing Only");

        store.IsSuccess.Should().BeTrue();
        purchasing.IsSuccess.Should().BeTrue();
        recorder.Events.Should().Equal(
            ("store", Started),
            ("store", Committed),
            ("purchasing", Started),
            ("purchasing", Committed));
        (await StoreNamesAsync(host)).Should().Contain("Store Only").And.NotContain("Purchasing Only");
        (await PurchasingNamesAsync(host)).Should().Contain("Purchasing Only").And.NotContain("Store Only");
    }

    [Fact]
    public async Task A_failing_write_in_one_context_leaves_the_other_committed()
    {
        var recorder = new TransactionRecorder();
        await using var host = await StartAsync(recorder);

        var purchasing = await InsertIntoPurchasingAsync(host, "Kept");
        var store = await InsertIntoStoreAsync(host, StoreSupplierTripwire.Name);

        purchasing.IsSuccess.Should().BeTrue();
        store.IsSuccess.Should().BeFalse();
        store.Problem!.Kind.Should().Be(ProblemKind.Conflict);
        store.Problem.Message.Should().Be("The store refuses this supplier after saving it.");
        recorder.Events.Should().Equal(
            ("purchasing", Started),
            ("purchasing", Committed),
            ("store", Started),
            ("store", RolledBack));
        (await StoreNamesAsync(host)).Should().NotContain(StoreSupplierTripwire.Name);
        (await PurchasingNamesAsync(host)).Should().Contain("Kept");
    }

    [Fact]
    public async Task Both_contexts_serve_OData_on_their_databases()
    {
        await using var host = await StartAsync(new TransactionRecorder());
        (await InsertIntoStoreAsync(host, "Store New")).IsSuccess.Should().BeTrue();
        (await InsertIntoPurchasingAsync(host, "Purchasing New")).IsSuccess.Should().BeTrue();
        (await InsertIntoPurchasingAsync(host, "Purchasing Newer")).IsSuccess.Should().BeTrue();
        using var client = host.Client();

        var store = await client.GetAsync("/store/odata/Suppliers/$count", Ct);
        var purchasing = await client.GetAsync("/purchasing/odata/Suppliers/$count", Ct);

        store.StatusCode.Should().Be(HttpStatusCode.OK, await store.Content.ReadAsStringAsync(Ct));
        purchasing.StatusCode.Should().Be(HttpStatusCode.OK, await purchasing.Content.ReadAsStringAsync(Ct));

        // Tenant 1 has two seeded suppliers in each database; the store got one more, purchasing two.
        (await store.Content.ReadAsStringAsync(Ct)).Should().Be("3");
        (await purchasing.Content.ReadAsStringAsync(Ct)).Should().Be("4");
    }

    // The recorder sees the transactions of the application's writes only: the seed's are cleared once the host runs.
    private static async Task<TwoContextHost> StartAsync(TransactionRecorder recorder)
    {
        var host = await TwoContextHost.StartAsync(
            purchasingOnSqlite: true,
            storeOptions: o => o.AddInterceptors(new TransactionInterceptor("store", recorder)),
            purchasingOptions: o => o.AddInterceptors(new TransactionInterceptor("purchasing", recorder)));
        recorder.Clear();
        return host;
    }

    private static async Task<ApiResult<Supplier>> InsertIntoStoreAsync(TwoContextHost host, string name)
    {
        await using var scope = host.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<IApi<StoreContext>>()
            .For(TwoContextHost.Alice).For(new Tenant(1)).InsertAsync(NewSupplier(name), Ct);
    }

    private static async Task<ApiResult<Supplier>> InsertIntoPurchasingAsync(TwoContextHost host, string name)
    {
        await using var scope = host.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<IApi<PurchasingContext>>()
            .For(TwoContextHost.Alice).For(new Tenant(1)).For(new Buyer(TwoContextHost.DefaultBuyer)).InsertAsync(NewSupplier(name), Ct);
    }

    private static Supplier NewSupplier(string name) => new() { Code = name.ToUpperInvariant(), Name = name, TenantId = 1 };

    private static async Task<List<string>> StoreNamesAsync(TwoContextHost host)
    {
        await using var db = host.RawStore();
        return await db.Suppliers.Select(s => s.Name).ToListAsync(Ct);
    }

    private static async Task<List<string>> PurchasingNamesAsync(TwoContextHost host)
    {
        await using var db = host.RawPurchasing();
        return await db.Suppliers.Select(s => s.Name).ToListAsync(Ct);
    }

    /// <summary>
    /// The transaction events of both contexts, in the order they happened.
    /// </summary>
    private sealed class TransactionRecorder
    {
        private readonly ConcurrentQueue<(string Context, string Event)> _events = new();

        /// <summary>Gets the events recorded since the last <see cref="Clear"/>.</summary>
        public IReadOnlyList<(string Context, string Event)> Events => [.. _events];

        /// <summary>Records one event.</summary>
        /// <param name="context">The context's name.</param>
        /// <param name="event">What happened to its transaction.</param>
        public void Add(string context, string @event) => _events.Enqueue((context, @event));

        /// <summary>Forgets what was recorded.</summary>
        public void Clear() => _events.Clear();
    }

    /// <summary>
    /// Records the start, commit and rollback of one context's transactions.
    /// </summary>
    /// <param name="context">The context's name.</param>
    /// <param name="recorder">Where the events go.</param>
    private sealed class TransactionInterceptor(string context, TransactionRecorder recorder) : DbTransactionInterceptor
    {
        public override DbTransaction TransactionStarted(DbConnection connection, TransactionEndEventData eventData, DbTransaction result)
        {
            recorder.Add(context, Started);
            return result;
        }

        public override ValueTask<DbTransaction> TransactionStartedAsync(
            DbConnection connection, TransactionEndEventData eventData, DbTransaction result, CancellationToken cancellationToken = default)
        {
            recorder.Add(context, Started);
            return ValueTask.FromResult(result);
        }

        public override void TransactionCommitted(DbTransaction transaction, TransactionEndEventData eventData)
            => recorder.Add(context, Committed);

        public override Task TransactionCommittedAsync(
            DbTransaction transaction, TransactionEndEventData eventData, CancellationToken cancellationToken = default)
        {
            recorder.Add(context, Committed);
            return Task.CompletedTask;
        }

        public override void TransactionRolledBack(DbTransaction transaction, TransactionEndEventData eventData)
            => recorder.Add(context, RolledBack);

        public override Task TransactionRolledBackAsync(
            DbTransaction transaction, TransactionEndEventData eventData, CancellationToken cancellationToken = default)
        {
            recorder.Add(context, RolledBack);
            return Task.CompletedTask;
        }
    }
}
