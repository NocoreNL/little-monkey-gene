// Probe result: which limited nested collection shapes EF Core translates, written as plain LINQ with no Core options.
// Probed on SQLite, SQL Server and PostgreSQL (EF Core 11.0.0).
//
// | Shape (projection, limit is Take(n) on the collection)                                         | SQLite | SQL Server | PostgreSQL |
// |------------------------------------------------------------------------------------------------|--------|------------|------------|
// | Customers -> Orders.Take(n) with o.Lines.Count(filter) below                                   | yes    | yes        | yes        |
// | Customers -> Orders.Where(o => o.Lines.Any(filter)).OrderBy.Take(n)                            | yes    | yes        | yes        |
// | Orders -> Lines ordered by the guard rank, then l.ShipTo.City, then key, Take(n)               | yes    | yes        | yes        |
// | Orders -> Lines.Where.OrderBy.ThenBy.Take(n), a leaf collection                                | yes    | yes        | yes        |
// | Customers -> Orders.Take(n) -> Lines.Take(n), a limited collection that selects a collection   | NO     | yes        | yes        |
// | Customers -> Orders.Take(n) -> Lines, the collection below not limited                         | NO     | yes        | yes        |
// | Orders -> Lines.OrderBy(Id).Take(n) selecting a reference, as Core projects it (hook filter)   | NO     | yes        | yes        |
//
// SQLite throws InvalidOperationException ("... requires the SQL APPLY operation") for the three NO rows. Where a shape
// translates, the limit is in SQL on every provider (ROW_NUMBER window, or APPLY / LATERAL with TOP / FETCH / LIMIT).
// A limited collection is therefore the problem only when a collection or a reference is selected below it; a count, an Any,
// and an ordering through a reference do not need APPLY.

using System.Collections.Concurrent;
using LittleMonkeyGene.Core.Tests.Sales;
using LittleMonkeyGene.Testing;
using Microsoft.EntityFrameworkCore;

namespace LittleMonkeyGene.Core.Tests;

public sealed class NestedLimitProbeTests : IDisposable
{
    private readonly ConcurrentQueue<string> _sql = new();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private SalesDb Db { get; } = SalesDb.CreateSeeded();

    [Fact]
    public Task A_limited_collection_with_a_counted_collection_below_is_limited_in_sql_on_every_provider()
        => AssertLimitedInSqlAsync(CountedBelowAsync);

    [Fact]
    public Task A_limited_collection_filtered_with_any_is_limited_in_sql_on_every_provider()
        => AssertLimitedInSqlAsync(AnyFilterAsync);

    [Fact]
    public Task A_limited_collection_ordered_by_a_reference_with_the_guards_rank_is_limited_in_sql_on_every_provider()
        => AssertLimitedInSqlAsync(OrderedByReferenceAsync);

    [Fact]
    public Task A_limited_leaf_collection_with_a_filter_and_ordering_is_limited_in_sql_on_every_provider()
        => AssertLimitedInSqlAsync(LeafAsync);

    [Fact(Skip = SkipReasons.SqliteLacksApply, SkipUnless = nameof(TestProviders.IsSqlite), SkipType = typeof(TestProviders))]
    public Task On_sqlite_a_limited_collection_that_selects_a_navigation_does_not_translate()
        => AssertDoesNotTranslateAsync(NavigationBelowAsync);

    [Fact(Skip = SkipReasons.ServerApplyBehaviour, SkipUnless = nameof(TestProviders.IsServer), SkipType = typeof(TestProviders))]
    public Task On_servers_a_limited_collection_that_selects_a_navigation_is_limited_in_sql()
        => AssertLimitedInSqlAsync(NavigationBelowAsync);

    [Fact(Skip = SkipReasons.SqliteLacksApply, SkipUnless = nameof(TestProviders.IsSqlite), SkipType = typeof(TestProviders))]
    public Task On_sqlite_a_limited_collection_with_an_unlimited_collection_below_does_not_translate()
        => AssertDoesNotTranslateAsync(NavigationBelowOuterOnlyAsync);

    [Fact(Skip = SkipReasons.ServerApplyBehaviour, SkipUnless = nameof(TestProviders.IsServer), SkipType = typeof(TestProviders))]
    public Task On_servers_a_limited_collection_with_an_unlimited_collection_below_is_limited_in_sql()
        => AssertLimitedInSqlAsync(NavigationBelowOuterOnlyAsync);

    [Fact(Skip = SkipReasons.SqliteLacksApply, SkipUnless = nameof(TestProviders.IsSqlite), SkipType = typeof(TestProviders))]
    public Task On_sqlite_a_limited_collection_that_selects_a_reference_does_not_translate()
        => AssertDoesNotTranslateAsync(ReferenceBelowAsync);

    [Fact(Skip = SkipReasons.ServerApplyBehaviour, SkipUnless = nameof(TestProviders.IsServer), SkipType = typeof(TestProviders))]
    public Task On_servers_a_limited_collection_that_selects_a_reference_is_limited_in_sql()
        => AssertLimitedInSqlAsync(ReferenceBelowAsync);

    public void Dispose() => Db.Dispose();

    // Customers -> Orders.Take(n) -> a count of the lines.
    private async Task<Result> CountedBelowAsync(int? take)
    {
        await using var context = NewContext();
        return take is { } n
            ? await RunAsync(
                context.Customers.OrderBy(c => c.Id).Select(c => new { c.Id, Children = c.Orders.OrderBy(o => o.Id).Take(n).Select(o => new { o.Id, Count = o.Lines.Count(l => l.TenantId == 1) }) }),
                r => r.Children.Select(o => (r.Id, $"{o.Id}/{o.Count}")))
            : await RunAsync(
                context.Customers.OrderBy(c => c.Id).Select(c => new { c.Id, Children = c.Orders.OrderBy(o => o.Id).Select(o => new { o.Id, Count = o.Lines.Count(l => l.TenantId == 1) }) }),
                r => r.Children.Select(o => (r.Id, $"{o.Id}/{o.Count}")));
    }

    // Customers -> Orders filtered by Any over the lines, ordered, Take(n).
    private async Task<Result> AnyFilterAsync(int? take)
    {
        await using var context = NewContext();
        return take is { } n
            ? await RunAsync(
                context.Customers.OrderBy(c => c.Id).Select(c => new { c.Id, Children = c.Orders.Where(o => o.Lines.Any(l => l.TenantId == 1 && l.Quantity > 1)).OrderBy(o => o.Id).Take(n).Select(o => new { o.Id }) }),
                r => r.Children.Select(o => (r.Id, $"{o.Id}")))
            : await RunAsync(
                context.Customers.OrderBy(c => c.Id).Select(c => new { c.Id, Children = c.Orders.Where(o => o.Lines.Any(l => l.TenantId == 1 && l.Quantity > 1)).OrderBy(o => o.Id).Select(o => new { o.Id }) }),
                r => r.Children.Select(o => (r.Id, $"{o.Id}")));
    }

    // Orders -> Lines ordered by the rank of the guard, the city of the ship-to reference and the key, Take(n).
    private async Task<Result> OrderedByReferenceAsync(int? take)
    {
        await using var context = NewContext();
        return take is { } n
            ? await RunAsync(
                context.Orders.OrderBy(o => o.Id).Select(o => new { o.Id, Children = o.Lines.OrderBy(l => l.ShipTo == null || l.ShipTo.TenantId == 1 ? 0 : 1).ThenBy(l => l.ShipTo!.City).ThenBy(l => l.Id).Take(n).Select(l => new { l.Id }) }),
                r => r.Children.Select(l => (r.Id, $"{l.Id}")))
            : await RunAsync(
                context.Orders.OrderBy(o => o.Id).Select(o => new { o.Id, Children = o.Lines.OrderBy(l => l.ShipTo == null || l.ShipTo.TenantId == 1 ? 0 : 1).ThenBy(l => l.ShipTo!.City).ThenBy(l => l.Id).Select(l => new { l.Id }) }),
                r => r.Children.Select(l => (r.Id, $"{l.Id}")));
    }

    // Orders -> Lines filtered and ordered, Take(n): a limited leaf collection.
    private async Task<Result> LeafAsync(int? take)
    {
        await using var context = NewContext();
        return take is { } n
            ? await RunAsync(
                context.Orders.OrderBy(o => o.Id).Select(o => new { o.Id, Children = o.Lines.Where(l => l.TenantId == 1).OrderBy(l => l.ProductName).ThenBy(l => l.Id).Take(n).Select(l => new { l.Id, l.ProductName }) }),
                r => r.Children.Select(l => (r.Id, $"{l.Id}/{l.ProductName}")))
            : await RunAsync(
                context.Orders.OrderBy(o => o.Id).Select(o => new { o.Id, Children = o.Lines.Where(l => l.TenantId == 1).OrderBy(l => l.ProductName).ThenBy(l => l.Id).Select(l => new { l.Id, l.ProductName }) }),
                r => r.Children.Select(l => (r.Id, $"{l.Id}/{l.ProductName}")));
    }

    // Customers -> Orders.Take(n) -> Lines.Take(n): as ProjectionTests' NavigationBelowCollection with a collection limit.
    private async Task<Result> NavigationBelowAsync(int? take)
    {
        await using var context = NewContext();
        return take is { } n
            ? await RunAsync(
                context.Customers.OrderBy(c => c.Id).Select(c => new { c.Id, Children = c.Orders.OrderBy(o => o.Id).Take(n).Select(o => new { o.Id, Lines = o.Lines.OrderBy(l => l.Id).Take(n).Select(l => new { l.Id }) }) }),
                r => r.Children.Select(o => (r.Id, $"{o.Id}/{string.Join(',', o.Lines.Select(l => l.Id))}")))
            : await RunAsync(
                context.Customers.OrderBy(c => c.Id).Select(c => new { c.Id, Children = c.Orders.OrderBy(o => o.Id).Select(o => new { o.Id, Lines = o.Lines.OrderBy(l => l.Id).Select(l => new { l.Id }) }) }),
                r => r.Children.Select(o => (r.Id, $"{o.Id}/{string.Join(',', o.Lines.Select(l => l.Id))}")));
    }

    // Customers -> Orders.Take(n) -> Lines, the lines not limited.
    private async Task<Result> NavigationBelowOuterOnlyAsync(int? take)
    {
        await using var context = NewContext();
        return take is { } n
            ? await RunAsync(
                context.Customers.OrderBy(c => c.Id).Select(c => new { c.Id, Children = c.Orders.OrderBy(o => o.Id).Take(n).Select(o => new { o.Id, Lines = o.Lines.OrderBy(l => l.Id).Select(l => new { l.Id }) }) }),
                r => r.Children.Select(o => (r.Id, $"{o.Id}/{string.Join(',', o.Lines.Select(l => l.Id))}")))
            : await RunAsync(
                context.Customers.OrderBy(c => c.Id).Select(c => new { c.Id, Children = c.Orders.OrderBy(o => o.Id).Select(o => new { o.Id, Lines = o.Lines.OrderBy(l => l.Id).Select(l => new { l.Id }) }) }),
                r => r.Children.Select(o => (r.Id, $"{o.Id}/{string.Join(',', o.Lines.Select(l => l.Id))}")));
    }

    // Orders -> Lines.OrderBy(key).Take(n) -> ShipTo as ProjectionBuilder builds a reference: an entity created
    // only where the reference exists and its hook filter holds, null otherwise.
    private async Task<Result> ReferenceBelowAsync(int? take)
    {
        await using var context = NewContext();
        return take is { } n
            ? await RunAsync(
                context.Orders.OrderBy(o => o.Id).Select(o => new { o.Id, Children = o.Lines.OrderBy(l => l.Id).Take(n).Select(l => new OrderLine { Id = l.Id, ShipTo = l.ShipTo != null && l.ShipTo.TenantId == 1 ? new Address { Id = l.ShipTo.Id, City = l.ShipTo.City } : null }) }),
                r => r.Children.Select(l => (r.Id, $"{l.Id}/{l.ShipTo?.City}")))
            : await RunAsync(
                context.Orders.OrderBy(o => o.Id).Select(o => new { o.Id, Children = o.Lines.OrderBy(l => l.Id).Select(l => new OrderLine { Id = l.Id, ShipTo = l.ShipTo != null && l.ShipTo.TenantId == 1 ? new Address { Id = l.ShipTo.Id, City = l.ShipTo.City } : null }) }),
                r => r.Children.Select(l => (r.Id, $"{l.Id}/{l.ShipTo?.City}")));
    }

    private async Task AssertDoesNotTranslateAsync(Func<int?, Task<Result>> run)
    {
        await SeedMoreAsync();

        var limited = () => run(1);
        var unlimited = await run(null);

        await limited.Should().ThrowAsync<InvalidOperationException>().WithMessage("*APPLY*");
        unlimited.Pairs.Should().NotBeEmpty();
    }

    private async Task AssertLimitedInSqlAsync(Func<int?, Task<Result>> run)
    {
        await SeedMoreAsync();

        var unlimited = await run(null);
        var aboveAll = await run(100);
        var one = await run(1);

        unlimited.Pairs.Should().NotBeEmpty();
        unlimited.Pairs.GroupBy(p => p.Parent).Should().Contain(g => g.Count() > 1, "the seed has a parent with several children, so the limit matters");
        aboveAll.Pairs.Order().Should().Equal(unlimited.Pairs.Order(), "a limit above the largest collection changes nothing");
        one.Pairs.Should().NotBeEmpty();
        one.Pairs.GroupBy(p => p.Parent).Should().OnlyContain(g => g.Count() == 1, "Take(1) keeps one child per parent");
        SqlLimits.IsLimitedInSql(one.Sql).Should().BeTrue("the limit is in the SQL: " + one.Sql);
    }

    private async Task<Result> RunAsync<TRow>(IQueryable<TRow> query, Func<TRow, IEnumerable<(int Parent, string Child)>> pairs)
    {
        _sql.Clear();
        var rows = await query.ToListAsync(Ct);
        return new Result([.. rows.SelectMany(pairs)], string.Join('\n', _sql));
    }

    private SalesContext NewContext() => Db.NewContext(_sql.Enqueue);

    private async Task SeedMoreAsync()
    {
        await using var context = Db.NewContext();
        context.Addresses.AddRange(
            new Address { Id = 4, City = "Zwolle", TenantId = 1 },
            new Address { Id = 5, City = "Arnhem", TenantId = 2 });
        context.Orders.AddRange(
            new Order
            {
                Id = 5,
                CustomerId = 1,
                Lines =
                [
                    new OrderLine { Id = 5, ProductName = "Nail", Quantity = 2, TenantId = 1, ShipToId = 4 },
                    new OrderLine { Id = 6, ProductName = "Screw", Quantity = 2, TenantId = 1, ShipToId = 5 },
                    new OrderLine { Id = 7, ProductName = "Bolt", Quantity = 2, TenantId = 1 },
                ],
            },
            new Order
            {
                Id = 6,
                CustomerId = 1,
                Lines =
                [
                    new OrderLine { Id = 8, ProductName = "Glue", Quantity = 2, TenantId = 1, ShipToId = 4 },
                    new OrderLine { Id = 9, ProductName = "Tape", Quantity = 2, TenantId = 1, ShipToId = 5 },
                    new OrderLine { Id = 10, ProductName = "Rope", Quantity = 2, TenantId = 1 },
                ],
            });
        context.OrderLines.Add(new OrderLine { Id = 11, OrderId = 3, ProductName = "File", Quantity = 3, TenantId = 1, ShipToId = 4 });
        await context.SaveChangesAsync(Ct);
        Db.Database.ResetKeySequences(context);
    }

    private sealed record Result(IReadOnlyList<(int Parent, string Child)> Pairs, string Sql);
}
