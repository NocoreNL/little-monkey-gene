using System.Collections.Concurrent;
using System.Linq.Expressions;
using System.Security.Claims;
using System.Text.RegularExpressions;
using LittleMonkeyGene.Core.Tests.Sales;
using LittleMonkeyGene.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using static LittleMonkeyGene.Core.Tests.SalesSelections;

namespace LittleMonkeyGene.Core.Tests;

public sealed class ProjectionTests : IDisposable
{
    private static readonly ClaimsPrincipal User = new(new ClaimsIdentity([new Claim("sub", "user")], "test"));

    private readonly ConcurrentQueue<string> _sql = new();

    private ServiceProvider? _provider;

    // The shapes task 3 probed, as Core selections; the limit is Take = 1 on the navigation under test (Top).
    // The count below a limited collection is a selected collection with Count set: Core always selects a counted navigation.
    public static TheoryData<string, bool> ProbedShapes => new()
    {
        { "orders-limited-with-counted-lines", true },
        { "orders-filtered-by-any-limited", false },
        { "lines-ordered-by-reference-limited", false },
        { "lines-filtered-ordered-limited-leaf", false },
        { "orders-limited-lines-limited", true },
        { "orders-limited-lines-unlimited", true },
        { "lines-limited-selecting-reference", true },
        { "orders-unlimited-lines-limited-leaf", false },
        { "orders-skipped-lines-unlimited", true },
        { "orders-unlimited-lines-unlimited", false },
    };

    // The shapes that cut a collection at Take = 1; the rest are controls that are not cut.
    public static TheoryData<string, bool> LimitedShapes
    {
        get
        {
            var data = new TheoryData<string, bool>();
            foreach (var row in ProbedShapes.Where(r => r.Data.Item1 is not ("orders-skipped-lines-unlimited" or "orders-unlimited-lines-unlimited")))
            {
                data.Add(row.Data.Item1, row.Data.Item2);
            }

            return data;
        }
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static Regex RowLimit { get; } = new(@"ROW_NUMBER\(\) OVER\(PARTITION BY", RegexOptions.None, TimeSpan.FromSeconds(5));

    private static Regex LinesFilteredBeforeTheLimit { get; } = new(
        $@"FROM {SqlPatterns.IdentifierPattern("OrderLines")} AS \W?(\w+)\W?\s+WHERE \W?\1\W?\.{SqlPatterns.IdentifierPattern("TenantId")} = @\w+\s+\) AS \W?\w+\W?\s+WHERE \W?\w+\W?\.{SqlPatterns.IdentifierPattern("row")} <= @\w+",
        RegexOptions.None,
        TimeSpan.FromSeconds(5));

    private static Regex TenantLiteral { get; } = new($@"{SqlPatterns.IdentifierPattern("TenantId")}\s*=\s*\d", RegexOptions.None, TimeSpan.FromSeconds(5));

    private SalesDb Db { get; } = SalesDb.CreateSeeded();

    [Fact]
    public async Task Projects_only_selected_members_and_keys()
    {
        var withoutKey = Caller().Query<Customer>().Project(Customers([M((Customer c) => c.Name)]));

        await ((Func<Task>)(() => withoutKey.ToListAsync(Ct))).Should()
            .ThrowAsync<InvalidOperationException>().WithMessage("*Id*");

        var result = await Caller().Query<Customer>()
            .Project(Customers([M((Customer c) => c.Id), M((Customer c) => c.Name)]))
            .ToListAsync(Ct);

        result.Value.Select(c => c.Name).Order().Should().Equal("Ann", "Cid");
        result.Value.Should().AllSatisfy(c =>
        {
            c.Age.Should().Be(0);
            c.TenantId.Should().Be(0);
            c.Address.Should().BeNull();
        });
    }

    [Fact]
    public async Task Collection_filters_apply_at_the_navigation()
    {
        // Cid (tenant 1) has order 3 with a tenant 1 line (Saw) and a tenant 2 line (Secret).
        var selection = Customers(
            [M((Customer c) => c.Id)],
            new NavigationSelection("Orders", Orders(
                [M((Order o) => o.Id)],
                new NavigationSelection("Lines", Lines([M((OrderLine l) => l.Id), M((OrderLine l) => l.ProductName)])))));

        var result = await Caller().Query<Customer>().Project(selection).ToListAsync(Ct);

        var lines = result.Value.SelectMany(c => c.Orders).SelectMany(o => o.Lines).ToList();
        lines.Select(l => l.ProductName).Order().Should().Equal("Hammer", "Saw");
        result.Value.Single(c => c.Id == 3).Orders.Single().Lines.Select(l => l.ProductName).Should().Equal("Saw");
    }

    [Fact]
    public async Task Missing_and_hidden_references_read_as_null()
    {
        await AddAsync(new Customer { Id = 4, Name = "Dee", TenantId = 1 });
        var selection = Customers(
            [M((Customer c) => c.Id)],
            new NavigationSelection("Address", Addresses([M((Address a) => a.Id), M((Address a) => a.City)])));

        var result = await Caller().Query<Customer>().Project(selection).ToListAsync(Ct);

        result.Value.Single(c => c.Id == 4).Address.Should().BeNull(); // missing
        result.Value.Single(c => c.Id == 3).Address.Should().BeNull(); // tenant 2 address
        result.Value.Single(c => c.Id == 1).Address!.City.Should().Be("Amsterdam");
    }

    [Fact]
    public async Task Two_levels_apply_filters_on_each_level()
    {
        var result = await Caller().Query<Order>().Project(OrdersToAddresses()).ToListAsync(Ct);

        var byId = result.Value.ToDictionary(o => o.Id);
        byId[1].Customer!.Address!.City.Should().Be("Amsterdam");
        byId[2].Customer.Should().BeNull(); // Bob is tenant 2
        byId[3].Customer!.Name.Should().Be("Cid");
        byId[3].Customer!.Address.Should().BeNull(); // Cid's address is tenant 2
        byId[4].Customer.Should().BeNull(); // no customer
    }

    [Fact]
    public async Task A_denied_type_in_the_selection_denies_the_operation()
    {
        var result = await Caller(customer: c => c.Authorize<DenyCustomers>()).Query<Order>()
            .Project(Orders([M((Order o) => o.Id)], new NavigationSelection("Customer", Customers([M((Customer c) => c.Id)]))))
            .ToListAsync(Ct);

        result.IsSuccess.Should().BeFalse();
        result.Problem!.Kind.Should().Be(ProblemKind.Forbidden);
    }

    [Fact]
    public void Depth_is_reported_with_its_path()
    {
        var threeLevelSelection = Customers(
            [M((Customer c) => c.Id)],
            new NavigationSelection("Orders", OrdersToAddresses()));

        threeLevelSelection.Depth.Should().Be(3);
        EntitySelection.PathDeeperThan(threeLevelSelection, 2).Should().Be("Orders/Customer/Address");
        EntitySelection.PathDeeperThan(threeLevelSelection, 3).Should().BeNull();
        Customers([M((Customer c) => c.Id)]).Depth.Should().Be(0);
    }

    [Fact]
    public async Task Literals_in_filters_are_parameters()
    {
        var selection = Customers(
            [M((Customer c) => c.Id)],
            new NavigationSelection("Address", Addresses([M((Address a) => a.Id)])),
            new NavigationSelection("Orders", Orders(
                [M((Order o) => o.Id)],
                new NavigationSelection("Lines", Lines([M((OrderLine l) => l.Id)])))));

        var result = await Caller().Query<Customer>().Project(selection).ToListAsync(Ct);

        result.IsSuccess.Should().BeTrue();
        var sql = _sql.Should().ContainSingle().Subject;
        sql.Should().Contain("@");
        TenantLiteral.IsMatch(sql).Should().BeFalse(sql);
    }

    [Fact]
    public async Task A_collection_limit_is_applied_in_sql_after_the_filters()
    {
        // Order 3 gets three more tenant 1 lines, added in descending key order; line 4 (Secret) stays hidden.
        foreach (var id in new[] { 7, 6, 5 })
        {
            await AddAsync(new OrderLine { Id = id, OrderId = 3, ProductName = "Extra " + id, Quantity = 1, TenantId = 1 });
        }

        var limited = await Caller().Query<Order>().Project(OrdersWithLines(), collectionLimit: 2).ToListAsync(Ct);

        // The filter applies before the limit, and the limit keeps the lowest keys.
        limited.Value.Single(o => o.Id == 3).Lines.Select(l => l.Id).Should().Equal(3, 5);
        limited.Value.Single(o => o.Id == 1).Lines.Select(l => l.Id).Should().Equal(1);
        var sql = _sql.Should().ContainSingle("the limited projection is one statement").Subject;
        RowLimit.Matches(sql).Should().HaveCount(1, "the lines are limited in the database: " + sql);
        LinesFilteredBeforeTheLimit.IsMatch(sql).Should().BeTrue("the lines' filter applies before the ranking: " + sql);
        sql.Should().NotMatchRegex(@"<=\s*2\b", "the limit is a parameter");
    }

    [Fact]
    public async Task A_collection_limit_above_the_rows_changes_nothing()
    {
        var all = await Caller().Query<Order>().Project(OrdersWithLines()).ToListAsync(Ct);
        var limited = await Caller().Query<Order>().Project(OrdersWithLines(), collectionLimit: 10).ToListAsync(Ct);

        static IEnumerable<string> Flatten(IEnumerable<Order> orders)
            => orders.SelectMany(o => o.Lines.Select(l => $"{o.Id}/{l.Id}/{l.ProductName}"));

        Flatten(limited.Value).Order().Should().Equal(Flatten(all.Value).Order());
        Flatten(limited.Value).Should().NotBeEmpty();
        ((Action)(() => Caller().Query<Order>().Project(OrdersWithLines(), collectionLimit: -1))).Should().Throw<ArgumentOutOfRangeException>();
    }

    [Fact(Skip = SkipReasons.SqliteLacksApply, SkipUnless = nameof(TestProviders.IsSqlite), SkipType = typeof(TestProviders))]
    public async Task On_sqlite_a_limited_collection_that_selects_a_navigation_does_not_translate()
    {
        // A limit above a navigation needs APPLY (or LATERAL), which SQLite lacks; the GraphQL adapter therefore does
        // not limit nested collections on SQLite by default. Recorded here so a provider change shows up.
        var selection = NavigationBelowCollection();

        var limited = () => Caller().Query<Customer>().Project(selection, collectionLimit: 2).ToListAsync(Ct);
        var unlimited = await Caller().Query<Customer>().Project(selection).ToListAsync(Ct);

        await limited.Should().ThrowAsync<InvalidOperationException>().WithMessage("*APPLY*");
        unlimited.IsSuccess.Should().BeTrue();
    }

    [Fact(Skip = SkipReasons.ServerApplyBehaviour, SkipUnless = nameof(TestProviders.IsServer), SkipType = typeof(TestProviders))]
    public async Task On_servers_a_limited_collection_that_selects_a_navigation_translates()
    {
        var selection = NavigationBelowCollection();

        var limited = await Caller().Query<Customer>().Project(selection, collectionLimit: 2).ToListAsync(Ct);
        var unlimited = await Caller().Query<Customer>().Project(selection).ToListAsync(Ct);

        limited.IsSuccess.Should().BeTrue();
        Flatten(limited.Value).Should().NotBeEmpty().And.Equal(Flatten(unlimited.Value));

        static string[] Flatten(IEnumerable<Customer> customers) =>
            [.. customers.OrderBy(c => c.Id).SelectMany(c => c.Orders.OrderBy(o => o.Id).SelectMany(o => o.Lines.OrderBy(l => l.Id).Select(l => $"{c.Id}/{o.Id}/{l.Id}")))];
    }

    [Fact]
    public async Task Projection_follows_paging_and_counts_one_row_per_entity()
    {
        var result = await Caller().Query<Customer>().OrderBy(c => c.Name).Skip(1).Take(1)
            .Project(Customers([M((Customer c) => c.Id), M((Customer c) => c.Name)]))
            .ToListAsync(Ct);

        result.Value.Select(c => c.Name).Should().Equal("Cid");
    }

    [Fact]
    public void Project_is_allowed_once_and_last()
    {
        var projected = Caller().Query<Customer>().Project(Customers([M((Customer c) => c.Id)]));

        ((Action)(() => projected.Project(Customers([M((Customer c) => c.Id)])))).Should().Throw<InvalidOperationException>();
        ((Action)(() => projected.Where(c => c.Age > 1))).Should().Throw<InvalidOperationException>();
        ((Action)(() => projected.OrderBy(c => c.Age))).Should().Throw<InvalidOperationException>();
        ((Action)(() => projected.Take(1))).Should().Throw<InvalidOperationException>();
        ((Action)(() => projected.Skip(1))).Should().Throw<InvalidOperationException>();
        ((Action)(() => projected.Select(c => c.Address))).Should().Throw<InvalidOperationException>();
    }

    [Fact]
    public void Selection_rejects_malformed_members_and_duplicate_navigations()
    {
        ((Action)(() => Customers([M((Customer c) => c.Name.Length)]))).Should().Throw<ArgumentException>();
        ((Action)(() => Customers([M((Order o) => o.Id)]))).Should().Throw<ArgumentException>();
        ((Action)(() => Customers([M((Customer c) => ((INamed)c).Name)]))).Should().Throw<ArgumentException>();
        ((Action)(() => _ = new EntitySelection(Create(() => new Tenant(1)), [], []))).Should().Throw<ArgumentException>();

        var address = new NavigationSelection("Address", Addresses([M((Address a) => a.Id)]));
        ((Action)(() => Customers([M((Customer c) => c.Id)], address, address))).Should().Throw<ArgumentException>();
    }

    [Fact]
    public async Task A_navigation_or_owned_member_is_not_a_scalar_member()
    {
        foreach (var member in new[] { M((Customer c) => c.Address), M((Customer c) => c.Note), M((Customer c) => c.Contact) })
        {
            var query = Caller().Query<Customer>().Project(Customers([M((Customer c) => c.Id), member]));

            await ((Func<Task>)(() => query.ToListAsync(Ct))).Should().ThrowAsync<NotSupportedException>();
        }
    }

    [Fact]
    public async Task An_unregistered_navigation_is_refused()
    {
        var query = Caller().Query<Customer>()
            .Project(Customers([M((Customer c) => c.Id)], new NavigationSelection("Note", Customers([M((Customer c) => c.Id)]))));

        await ((Func<Task>)(() => query.ToListAsync(Ct))).Should().ThrowAsync<NotSupportedException>().WithMessage("*Note*");
    }

    [Theory]
    [MemberData(nameof(ProbedShapes))]
    public void Needs_lateral_join_matches_the_probes(string shape, bool needsLateralJoin)
        => ProjectionBuilder.NeedsLateralJoin(Probed(shape).Top).Should().Be(needsLateralJoin);

    [Fact]
    public void Only_a_navigation_with_its_own_skip_or_take_needs_a_lateral_join()
    {
        var below = new NavigationSelection("Lines", Lines([M((OrderLine l) => l.Id)]));

        ProjectionBuilder.NeedsLateralJoin(new NavigationSelection("Orders", Orders([M((Order o) => o.Id)], below))).Should().BeFalse();
        ProjectionBuilder.NeedsLateralJoin(new NavigationSelection("Orders", Orders([M((Order o) => o.Id)], below with { Take = 1 }))).Should().BeFalse();
        ProjectionBuilder.NeedsLateralJoin(new NavigationSelection("Orders", Orders([M((Order o) => o.Id)], below)) { Skip = 1 }).Should().BeTrue();
    }

    [Theory(Skip = SkipReasons.SqliteLacksApply, SkipUnless = nameof(TestProviders.IsSqlite), SkipType = typeof(TestProviders))]
    [MemberData(nameof(ProbedShapes))]
    public async Task On_sqlite_the_projection_fails_exactly_where_a_lateral_join_is_needed(string shape, bool needsLateralJoin)
    {
        await AddProbedRowsAsync();
        var probed = Probed(shape);

        var read = () => probed.ReadAsync(Caller(), Ct);

        if (needsLateralJoin)
        {
            await read.Should().ThrowAsync<InvalidOperationException>().WithMessage("*APPLY*");
        }
        else
        {
            (await read.Should().NotThrowAsync()).Subject.Should().NotBeEmpty();
        }
    }

    [Theory(Skip = SkipReasons.ServerApplyBehaviour, SkipUnless = nameof(TestProviders.IsServer), SkipType = typeof(TestProviders))]
    [MemberData(nameof(LimitedShapes))]
    public async Task On_servers_every_probed_shape_is_limited_through_the_projection(string shape, bool needsLateralJoin)
    {
        _ = needsLateralJoin;
        await AddProbedRowsAsync();
        var probed = Probed(shape);

        var children = await probed.ReadAsync(Caller(), Ct);

        children.Should().NotBeEmpty();
        children.Should().OnlyContain(count => count <= 1, "Take(1) keeps at most one child per parent");
        var sql = _sql.Should().ContainSingle("the projection is one statement").Subject;
        SqlLimits.IsLimitedInSql(sql).Should().BeTrue("the limit is in the SQL: " + sql);
    }

    public void Dispose()
    {
        _provider?.Dispose();
        Db.Dispose();
    }

    private static ProbedShape Probed(string shape)
    {
        var lineIds = new[] { M((OrderLine l) => l.Id) };
        var orderIds = new[] { M((Order o) => o.Id) };
        NavigationSelection OrdersWith(NavigationSelection? below, Func<NavigationSelection, NavigationSelection> options)
        {
            var top = options(new NavigationSelection("Orders", Orders(orderIds, below is null ? [] : [below])));
            return top;
        }

        static ProbedShape FromCustomers(NavigationSelection top, Func<Customer, IEnumerable<int>>? counts = null)
            => new(top, async (caller, ct) =>
            {
                var result = await caller.Query<Customer>().Project(Customers([M((Customer c) => c.Id)], top)).ToListAsync(ct);
                return [.. result.Value.SelectMany(counts ?? (c => [c.Orders.Count]))];
            });

        static ProbedShape FromOrders(NavigationSelection top)
            => new(top, async (caller, ct) =>
            {
                var result = await caller.Query<Order>().Project(Orders([M((Order o) => o.Id)], top)).ToListAsync(ct);
                return [.. result.Value.Select(o => o.Lines.Count)];
            });

        var lines = new NavigationSelection("Lines", Lines(lineIds));
        return shape switch
        {
            "orders-limited-with-counted-lines" => FromCustomers(OrdersWith(lines with { Count = true, Filter = Filter((OrderLine l) => l.Quantity > 0) }, o => o with { Take = 1 })),
            "orders-filtered-by-any-limited" => FromCustomers(OrdersWith(null, o => o with { Filter = Filter((Order x) => x.Lines.Any(l => l.Quantity > 1)), Ordering = [new(M((Order x) => x.Id), false)], Take = 1 })),
            "lines-ordered-by-reference-limited" => FromOrders(new NavigationSelection("Lines", Lines(lineIds)) { Ordering = [new(M((OrderLine l) => l.ShipTo!.City), false)], Take = 1 }),
            "lines-filtered-ordered-limited-leaf" => FromOrders(new NavigationSelection("Lines", Lines(lineIds)) { Filter = Filter((OrderLine l) => l.Quantity > 0), Ordering = [new(M((OrderLine l) => l.ProductName), false)], Take = 1 }),
            "orders-limited-lines-limited" => FromCustomers(OrdersWith(lines with { Take = 1 }, o => o with { Take = 1 })),
            "orders-limited-lines-unlimited" => FromCustomers(OrdersWith(lines, o => o with { Take = 1 })),
            "lines-limited-selecting-reference" => FromOrders(new NavigationSelection("Lines", Lines(lineIds, new NavigationSelection("ShipTo", Addresses([M((Address a) => a.Id), M((Address a) => a.City)])))) { Take = 1 }),
            "orders-unlimited-lines-limited-leaf" => FromCustomers(OrdersWith(lines with { Take = 1 }, o => o), c => c.Orders.Select(o => o.Lines.Count)),
            "orders-skipped-lines-unlimited" => FromCustomers(OrdersWith(lines, o => o with { Skip = 1 })),
            "orders-unlimited-lines-unlimited" => FromCustomers(OrdersWith(lines, o => o)),
            _ => throw new ArgumentOutOfRangeException(nameof(shape), shape, null),
        };
    }

    private static Expression<Func<T, bool>> Filter<T>(Expression<Func<T, bool>> filter) => filter;

    // customers { id orders { id lines { id } } }
    private static EntitySelection NavigationBelowCollection()
        => Customers(
            [M((Customer c) => c.Id)],
            new NavigationSelection("Orders", Orders(
                [M((Order o) => o.Id)],
                new NavigationSelection("Lines", Lines([M((OrderLine l) => l.Id)])))));

    // orders { id lines { id productName } }
    private static EntitySelection OrdersWithLines()
        => Orders([M((Order o) => o.Id)], new NavigationSelection("Lines", Lines([M((OrderLine l) => l.Id), M((OrderLine l) => l.ProductName)])));

    // orders { id customer { id name address { id city } } }
    private static EntitySelection OrdersToAddresses()
        => Orders(
            [M((Order o) => o.Id)],
            new NavigationSelection("Customer", Customers(
                [M((Customer c) => c.Id), M((Customer c) => c.Name)],
                new NavigationSelection("Address", Addresses([M((Address a) => a.Id), M((Address a) => a.City)])))));

    private async Task AddProbedRowsAsync()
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
            new Order { Id = 6, CustomerId = 1, Lines = [new OrderLine { Id = 8, ProductName = "Glue", Quantity = 2, TenantId = 1, ShipToId = 4 }] });
        context.OrderLines.Add(new OrderLine { Id = 11, OrderId = 3, ProductName = "File", Quantity = 3, TenantId = 1, ShipToId = 4 });
        await context.SaveChangesAsync(Ct);
        Db.Database.ResetKeySequences(context);
    }

    private async Task AddAsync(object entity)
    {
        await using var context = Db.NewContext();
        context.Add(entity);
        await context.SaveChangesAsync(Ct);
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
        services.AddTestModel<SalesContext>(SalesModel.Build(customer: customer, extra: b => b.CallerContext<Tenant, TenantContext>()));
        services.AddInProcessApi<SalesContext>();
        _provider = services.BuildServiceProvider();
        return _provider.GetRequiredService<IApi<SalesContext>>().For(User).With(new Tenant(1));
    }

    // A probed shape: the navigation under test and a read of the root that returns the child count per parent.
    private sealed record ProbedShape(NavigationSelection Top, Func<ApiCaller<SalesContext>, CancellationToken, Task<IReadOnlyList<int>>> ReadAsync);
}
