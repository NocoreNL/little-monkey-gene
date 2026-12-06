using System.Collections.Concurrent;
using System.Linq.Expressions;
using System.Security.Claims;
using System.Text.RegularExpressions;
using LittleMonkeyGene.Core.Tests.Ledger;
using LittleMonkeyGene.Core.Tests.Sales;
using LittleMonkeyGene.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using static LittleMonkeyGene.Core.Tests.SalesSelections;

namespace LittleMonkeyGene.Core.Tests;

public sealed class NestedOptionTests : IDisposable
{
    private static readonly ClaimsPrincipal User = new(new ClaimsIdentity([new Claim("sub", "user")], "test"));

    private readonly ConcurrentQueue<string> _sql = new();

    private ServiceProvider? _provider;

    private LedgerDb? _ledger;
    private ServiceProvider? _ledgerProvider;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static Regex WindowOrderedByKey { get; } = new(
        $@"ROW_NUMBER\(\) OVER\(PARTITION BY [^)]*ORDER BY \W?\w+\W?\.{SqlPatterns.IdentifierPattern("Id")}",
        RegexOptions.None,
        TimeSpan.FromSeconds(5));

    // The final ORDER BY: the order key, then the key of the lines; without it the lines come in no stated order.
    private static Regex OrderedByLineKeyLast { get; } = new(
        $@"ORDER BY \W?\w+\W?\.{SqlPatterns.IdentifierPattern("Id")}, \W?\w+\W?\.{SqlPatterns.IdentifierPattern("Id")}\s*$",
        RegexOptions.None,
        TimeSpan.FromSeconds(5));

    private SalesDb Db { get; } = SalesDb.CreateSeeded();

    [Fact]
    public async Task Options_on_a_reference_are_refused()
    {
        var query = Caller().Query<Order>().Project(
            Orders([M((Order o) => o.Id)], new NavigationSelection("Customer", Customers([M((Customer c) => c.Id)])) { Take = 1 }));

        await ((Func<Task>)(() => query.ToListAsync(Ct))).Should().ThrowAsync<NotSupportedException>().WithMessage("*Order.Customer*options*");
    }

    [Fact]
    public async Task Malformed_options_are_refused()
    {
        var lines = Lines([M((OrderLine l) => l.Id)]);
        ((Action)(() => _ = new NavigationSelection("Lines", lines) { Skip = -1 })).Should().Throw<ArgumentOutOfRangeException>();
        ((Action)(() => _ = new NavigationSelection("Lines", lines) { Take = -1 })).Should().Throw<ArgumentOutOfRangeException>();

        Expression<Func<Order, bool>> wrongType = o => o.Id == 1;
        await AnalysisOf(new NavigationSelection("Lines", lines) { Filter = wrongType }).Should().ThrowAsync<ArgumentException>().WithMessage("*Order.Lines*");

        Expression<Func<OrderLine, int>> notBool = l => l.Id;
        await AnalysisOf(new NavigationSelection("Lines", lines) { Filter = notBool }).Should().ThrowAsync<ArgumentException>().WithMessage("*bool*");

        Expression<Func<Order, int>> wrongKey = o => o.Id;
        await AnalysisOf(new NavigationSelection("Lines", lines) { Ordering = [new NavigationOrdering(wrongKey, false)] })
            .Should().ThrowAsync<ArgumentException>().WithMessage("*Order.Lines*");
    }

    [Fact]
    public async Task Nested_filter_reaching_a_denied_type_denies_the_operation()
    {
        Expression<Func<OrderLine, bool>> filter = l => l.Order.Customer!.Name == "Ann";
        var result = await DeniedCustomers(new NavigationSelection("Lines", Lines([M((OrderLine l) => l.Id)])) { Filter = filter });

        result.IsSuccess.Should().BeFalse();
        result.Problem!.Kind.Should().Be(ProblemKind.Forbidden);
    }

    [Fact]
    public async Task Nested_ordering_key_reaching_a_denied_type_denies_the_operation()
    {
        Expression<Func<OrderLine, string?>> key = l => l.Order.Customer!.Name;
        var result = await DeniedCustomers(
            new NavigationSelection("Lines", Lines([M((OrderLine l) => l.Id)])) { Ordering = [new NavigationOrdering(key, false)] });

        result.IsSuccess.Should().BeFalse();
        result.Problem!.Kind.Should().Be(ProblemKind.Forbidden);
    }

    [Fact]
    public async Task Nested_filter_at_the_first_level()
    {
        Expression<Func<Order, bool>> closed = o => o.Status == OrderStatus.Closed;
        var result = await Caller().Query<Customer>()
            .Project(Customers([M((Customer c) => c.Id)], new NavigationSelection("Orders", Orders([M((Order o) => o.Id)])) { Filter = closed }))
            .ToListAsync(Ct);

        result.Value.Single(c => c.Id == 1).Orders.Should().BeEmpty();
        result.Value.Single(c => c.Id == 3).Orders.Select(o => o.Id).Should().Equal(3);
    }

    [Fact]
    public async Task Nested_filter_is_combined_with_the_hook_filters()
    {
        Expression<Func<OrderLine, bool>> filter = l => l.Quantity >= 2;
        var result = await OrdersAsync(new NavigationSelection("Lines", LineNames()) { Filter = filter });

        // Drill (Quantity 5) passes the client filter but is tenant 2; Secret is hidden; Hammer has Quantity 1.
        Names(result, 2).Should().BeEmpty();
        Names(result, 3).Should().Equal("Saw");
        Names(result, 1).Should().BeEmpty();
    }

    [Fact]
    public async Task Nested_filter_navigations_are_guarded()
    {
        // Customer 3's address is in Berlin but tenant 2, so it is hidden at that place: no line reads its city.
        Expression<Func<OrderLine, bool>> filter = l => l.Order.Customer!.Address!.City == "Berlin";
        var result = await Caller().Query<Customer>()
            .Project(Customers(
                [M((Customer c) => c.Id)],
                new NavigationSelection("Orders", Orders([M((Order o) => o.Id)], new NavigationSelection("Lines", LineNames()) { Filter = filter }))))
            .ToListAsync(Ct);

        result.IsSuccess.Should().BeTrue();
        result.Value.SelectMany(c => c.Orders).SelectMany(o => o.Lines).Should().BeEmpty();
        result.Value.Single(c => c.Id == 3).Orders.Select(o => o.Id).Should().Equal(3);
    }

    [Fact]
    public async Task Nested_any_filter_is_guarded()
    {
        // Line 4 (Secret) is tenant 2, so it is hidden inside the predicate too.
        Expression<Func<Order, bool>> filter = o => o.Lines.Any(l => l.ProductName == "Secret");
        var result = await Caller().Query<Customer>()
            .Project(Customers([M((Customer c) => c.Id)], new NavigationSelection("Orders", Orders([M((Order o) => o.Id)])) { Filter = filter }))
            .ToListAsync(Ct);

        result.IsSuccess.Should().BeTrue();
        result.Value.SelectMany(c => c.Orders).Should().BeEmpty();
    }

    [Fact]
    public async Task Nested_ordering_with_skip_and_take()
    {
        await ArrangeLinesAsync();
        Expression<Func<OrderLine, string>> name = l => l.ProductName;
        NavigationOrdering[] byName = [new NavigationOrdering(name, Descending: true)];

        Names(await OrdersAsync(new NavigationSelection("Lines", LineNames()) { Ordering = byName, Skip = 0, Take = 1 }), 3).Should().Equal("Saw");
        Names(await OrdersAsync(new NavigationSelection("Lines", LineNames()) { Ordering = byName, Skip = 1, Take = 1 }), 3).Should().Equal("Chisel");
        Names(await OrdersAsync(new NavigationSelection("Lines", LineNames()) { Ordering = byName, Skip = 0 }), 3).Should().Equal("Saw", "Chisel", "Axe");
    }

    [Fact]
    public async Task Skip_and_take_without_ordering_order_by_key()
    {
        await ArrangeLinesAsync();

        Ids(await OrdersAsync(new NavigationSelection("Lines", LineNames()) { Take = 1 }), 3).Should().Equal(3);
        var sql = _sql.Should().ContainSingle().Subject;
        WindowOrderedByKey.IsMatch(sql).Should().BeTrue("the line key orders the window: " + sql);

        _sql.Clear();
        Ids(await OrdersAsync(new NavigationSelection("Lines", LineNames()) { Skip = 1, Take = 1 }), 3).Should().Equal(5);
        sql = _sql.Should().ContainSingle().Subject;
        WindowOrderedByKey.IsMatch(sql).Should().BeTrue("the line key orders the window: " + sql);
    }

    [Fact]
    public async Task Nested_ordering_puts_null_first_ascending_and_last_descending()
    {
        await ArrangeLinesAsync();
        Expression<Func<OrderLine, string?>> comment = l => l.Comment;

        Ids(await OrdersAsync(new NavigationSelection("Lines", LineNames()) { Ordering = [new NavigationOrdering(comment, false)], Take = 3 }), 3)
            .Should().Equal(3, 6, 5);
        Ids(await OrdersAsync(new NavigationSelection("Lines", LineNames()) { Ordering = [new NavigationOrdering(comment, true)], Take = 3 }), 3)
            .Should().Equal(5, 6, 3);
    }

    [Fact]
    public async Task Nested_ordering_by_a_required_value_adds_no_null_rank()
    {
        await ArrangeLinesAsync();
        Expression<Func<OrderLine, string>> name = l => l.ProductName;

        Names(await OrdersAsync(new NavigationSelection("Lines", LineNames()) { Ordering = [new NavigationOrdering(name, false)], Take = 3 }), 3)
            .Should().Equal("Axe", "Chisel", "Saw");
        var sql = _sql.Should().ContainSingle().Subject;
        Window(sql).Should().NotContain("CASE", "a required column needs neither rank nor null rank: " + sql);
    }

    [Fact]
    public async Task Nested_ordering_by_a_hidden_reference_uses_the_guarded_key()
    {
        await ArrangeLinesAsync();
        Expression<Func<OrderLine, string>> city = l => l.ShipTo!.City;

        // Line 5's ship-to (Berlin, tenant 2) is hidden, so it ranks last both ways; line 6 has none, which is null.
        Ids(await OrdersAsync(new NavigationSelection("Lines", LineNames()) { Ordering = [new NavigationOrdering(city, true)], Take = 3 }), 3)
            .Should().Equal(3, 6, 5);
        var sql = _sql.Should().ContainSingle().Subject;
        Window(sql).Should().Contain("CASE", "the lines are ordered by the rank first: " + sql);

        Ids(await OrdersAsync(new NavigationSelection("Lines", LineNames()) { Ordering = [new NavigationOrdering(city, false)], Take = 3 }), 3)
            .Should().Equal(6, 3, 5);
    }

    [Fact]
    public async Task Collection_limit_is_the_default_take()
    {
        await ArrangeLinesAsync();

        Ids(await OrdersAsync(new NavigationSelection("Lines", LineNames()), collectionLimit: 1), 3).Should().Equal(3);
        Ids(await OrdersAsync(new NavigationSelection("Lines", LineNames()) { Take = 2 }, collectionLimit: 1), 3).Should().Equal(3, 5);
    }

    [Fact]
    public async Task Limit_left_to_the_caller_keeps_filter_and_ordering()
    {
        await ArrangeLinesAsync();
        Expression<Func<OrderLine, string>> name = l => l.ProductName;

        var ordered = await OrdersAsync(
            new NavigationSelection("Lines", LineNames()) { LimitInDatabase = false, Ordering = [new NavigationOrdering(name, true)], Skip = 1, Take = 1 });

        Names(ordered, 3).Should().Equal("Saw", "Chisel", "Axe");
        var sql = _sql.Should().ContainSingle().Subject;
        SqlLimits.IsLimitedInSql(sql).Should().BeFalse("the caller pages the lines: " + sql);

        var unordered = await OrdersAsync(new NavigationSelection("Lines", LineNames()) { LimitInDatabase = false, Skip = 1, Take = 1 });

        Ids(unordered, 3).Should().Equal(3, 5, 6);

        // The database would return the lines in key order anyway, so the order itself does not show that the
        // lines are ordered: the SQL must order them by the line key after the order key.
        sql = _sql.Should().ContainSingle().Subject;
        OrderedByLineKeyLast.IsMatch(sql).Should().BeTrue("a page left to the caller still orders the lines by key: " + sql);
    }

    [Fact]
    public async Task Nested_count_ignores_skip_and_take_but_not_filters()
    {
        var result = await CustomersWithLinesAsync(new NavigationSelection("Lines", LineNames()) { Count = true, Skip = 0, Take = 0 });

        var orders = result.Value.SelectMany(c => c.Orders).ToList();
        CountTable.Find(orders.Single(o => o.Id == 3), "Lines").Should().Be(1, "Secret is hidden by the tenant filter");
        CountTable.Find(orders.Single(o => o.Id == 1), "Lines").Should().Be(1);
        orders.SelectMany(o => o.Lines).Should().BeEmpty();

        Expression<Func<OrderLine, bool>> atLeastTwo = l => l.Quantity >= 2;
        var filtered = await CustomersWithLinesAsync(
            new NavigationSelection("Lines", LineNames()) { Count = true, Skip = 0, Take = 0, Filter = atLeastTwo });

        var filteredOrders = filtered.Value.SelectMany(c => c.Orders).ToList();
        CountTable.Find(filteredOrders.Single(o => o.Id == 1), "Lines").Should().Be(0);
        CountTable.Find(filteredOrders.Single(o => o.Id == 3), "Lines").Should().Be(1);
    }

    [Fact]
    public async Task Count_is_absent_when_not_asked()
    {
        var result = await CustomersWithLinesAsync(new NavigationSelection("Lines", LineNames()));

        result.Value.SelectMany(c => c.Orders).Should().NotBeEmpty().And.AllSatisfy(o => CountTable.Find(o, "Lines").Should().BeNull());
    }

    [Fact]
    public async Task Count_and_tokens_both_attach()
    {
        _ledger = LedgerDb.CreateSeeded();
        var services = new ServiceCollection();
        services.AddScoped(_ => _ledger.NewContext());
        services.AddSingleton(new ApiModelBuilder()
            .Entity<Account>("Accounts", _ => { })
            .Entity<Posting>("Postings", _ => { })
            .Collection<Account, Posting>("Postings", a => a.Postings)
            .Build());
        services.AddInProcessApi<LedgerContext>();
        _ledgerProvider = services.BuildServiceProvider();
        var postings = new EntitySelection(Create(() => new Posting()), [M((Posting p) => p.Id)], []);
        var accounts = new EntitySelection(
            Create(() => new Account()),
            [M((Account a) => a.Id)],
            [new NavigationSelection("Postings", postings) { Count = true }],
            readsTokens: true);

        var result = await _ledgerProvider.GetRequiredService<IApi<LedgerContext>>().For(User).Query<Account>().OrderBy(a => a.Id).Project(accounts).ToListAsync(Ct);

        var first = result.Value.Single(a => a.Id == 1);
        TokenTable.Find(first).Should().Be(ConcurrencyToken.From([LedgerDb.FirstVersion]));
        CountTable.Find(first, "Postings").Should().Be(2);
        CountTable.Find(result.Value.Single(a => a.Id == 3), "Postings").Should().Be(0);
    }

    public void Dispose()
    {
        _provider?.Dispose();
        _ledgerProvider?.Dispose();
        _ledger?.Dispose();
        Db.Dispose();
    }

    private static EntitySelection LineNames() => Lines([M((OrderLine l) => l.Id), M((OrderLine l) => l.ProductName)]);

    private static IEnumerable<int> Ids(ApiResult<IReadOnlyList<Order>> result, int orderId)
        => result.Value.Single(o => o.Id == orderId).Lines.Select(l => l.Id);

    private static IEnumerable<string> Names(ApiResult<IReadOnlyList<Order>> result, int orderId)
        => result.Value.Single(o => o.Id == orderId).Lines.Select(l => l.ProductName);

    // The contents of the command's ROW_NUMBER() OVER(...) window, up to its balanced closing parenthesis.
    private static string Window(string sql)
    {
        const string start = "ROW_NUMBER() OVER(";
        var begin = sql.IndexOf(start, StringComparison.Ordinal);
        begin.Should().BeGreaterThanOrEqualTo(0, "the lines are limited in a window: " + sql);
        var depth = 1;
        for (var i = begin + start.Length; i < sql.Length; i++)
        {
            depth += sql[i] switch { '(' => 1, ')' => -1, _ => 0 };
            if (depth == 0)
            {
                return sql[(begin + start.Length)..i];
            }
        }

        throw new InvalidOperationException("The window is not closed: " + sql);
    }

    // customers { id orders { id lines { ... } } }
    private async Task<ApiResult<IReadOnlyList<Customer>>> CustomersWithLinesAsync(NavigationSelection lines)
        => await Caller().Query<Customer>()
            .Project(Customers([M((Customer c) => c.Id)], new NavigationSelection("Orders", Orders([M((Order o) => o.Id)], lines))))
            .ToListAsync(Ct);

    // orders { id lines { ... } } with Customer reads denied
    private async Task<ApiResult<IReadOnlyList<Order>>> DeniedCustomers(NavigationSelection lines)
        => await Caller(customer: c => c.Authorize<DenyCustomers>()).Query<Order>().Project(Orders([M((Order o) => o.Id)], lines)).ToListAsync(Ct);

    private Func<Task> AnalysisOf(NavigationSelection lines)
    {
        var query = Caller().Query<Order>().Project(Orders([M((Order o) => o.Id)], lines));
        return () => query.ToListAsync(Ct);
    }

    // Order 3 gets lines 5 "Axe" (ship-to address 2, Berlin, tenant 2) and 6 "Chisel" (no ship-to), and line 3 ships to
    // address 1 (Amsterdam, tenant 1). Under tenant 1 order 3 then has lines 3 "Saw", 5 "Axe" and 6 "Chisel".
    private async Task ArrangeLinesAsync()
    {
        await using var context = Db.NewContext();
        context.OrderLines.AddRange(
            new OrderLine { Id = 5, OrderId = 3, ProductName = "Axe", Quantity = 3, TenantId = 1, Comment = "b", ShipToId = 2 },
            new OrderLine { Id = 6, OrderId = 3, ProductName = "Chisel", Quantity = 4, TenantId = 1, Comment = "a" });
        var saw = await context.OrderLines.SingleAsync(l => l.Id == 3, Ct);
        saw.ShipToId = 1;
        await context.SaveChangesAsync(Ct);
        Db.Database.ResetKeySequences(context);
    }

    private async Task<ApiResult<IReadOnlyList<Order>>> OrdersAsync(NavigationSelection lines, int? collectionLimit = null)
    {
        _sql.Clear();
        return await Caller().Query<Order>().Project(Orders([M((Order o) => o.Id)], lines), collectionLimit).ToListAsync(Ct);
    }

    private ApiCaller<SalesContext> Caller(Action<EntityBuilder<Customer>>? customer = null)
    {
        if (_provider is not null)
        {
            return customer is null
                ? _provider.GetRequiredService<IApi<SalesContext>>().For(User).With(new Tenant(1))
                : throw new InvalidOperationException("The provider of this test is already built; configure it in the first call.");
        }

        var services = new ServiceCollection();
        services.AddDbContext<SalesContext>(o => Db.Database.Use(o)
            .LogTo(_sql.Enqueue, [RelationalEventId.CommandExecuted]));
        services.AddScoped<CurrentTenant>();
        services.AddScoped<TenantFilter>();
        services.AddScoped<DenyCustomers>();
        services.AddScoped<TenantContext>();
        services.AddSingleton(SalesModel.Build(customer: customer, extra: b => b.CallerContext<Tenant, TenantContext>()));
        services.AddInProcessApi<SalesContext>();
        _provider = services.BuildServiceProvider();
        return _provider.GetRequiredService<IApi<SalesContext>>().For(User).With(new Tenant(1));
    }
}
