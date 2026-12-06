using System.Collections.Concurrent;
using System.Linq.Expressions;
using System.Security.Claims;
using System.Text.RegularExpressions;
using LittleMonkeyGene.Core.Tests.Sales;
using LittleMonkeyGene.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;

namespace LittleMonkeyGene.Core.Tests;

public sealed class ProjectionTests : IDisposable
{
    private static readonly ClaimsPrincipal User = new(new ClaimsIdentity([new Claim("sub", "user")], "test"));

    private readonly ConcurrentQueue<string> _sql = new();

    private ServiceProvider? _provider;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static Regex RowLimit { get; } = new(@"ROW_NUMBER\(\) OVER\(PARTITION BY", RegexOptions.None, TimeSpan.FromSeconds(5));

    private static Regex LinesFilteredBeforeTheLimit { get; } = new(
        $@"FROM {Q("OrderLines")} AS {Alias(@"(\w+)")}\s+WHERE {Alias(@"\1")}\.{Q("TenantId")} = @\w+\s+\) AS {Alias(@"\w+")}\s+WHERE {Alias(@"\w+")}\.{Alias("row")} <= @\w+",
        RegexOptions.None,
        TimeSpan.FromSeconds(5));

    private static Regex TenantLiteral { get; } = new($@"{Q("TenantId")}\s*=\s*\d", RegexOptions.None, TimeSpan.FromSeconds(5));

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

    [Fact(Skip = "Asserts server behaviour: SQLite lacks APPLY.", SkipUnless = nameof(TestProviders.IsServer), SkipType = typeof(TestProviders))]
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
        ((Action)(() => new EntitySelection(Create(() => new Tenant(1)), [], []))).Should().Throw<ArgumentException>();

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

    public void Dispose()
    {
        _provider?.Dispose();
        Db.Dispose();
    }

    private static LambdaExpression M<T, TValue>(Expression<Func<T, TValue>> member) => member;

    private static NewExpression Create<T>(Expression<Func<T>> create) => (NewExpression)create.Body;

    private static EntitySelection Customers(LambdaExpression[] members, params NavigationSelection[] navigations)
        => new(Create(() => new Customer()), members, navigations);

    private static EntitySelection Orders(LambdaExpression[] members, params NavigationSelection[] navigations)
        => new(Create(() => new Order()), members, navigations);

    private static EntitySelection Lines(LambdaExpression[] members, params NavigationSelection[] navigations)
        => new(Create(() => new OrderLine()), members, navigations);

    private static EntitySelection Addresses(LambdaExpression[] members, params NavigationSelection[] navigations)
        => new(Create(() => new Address()), members, navigations);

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

    // The provider's quoting of an identifier, as a regular expression.
    private static string Q(string identifier) => Regex.Escape(SqlPatterns.Identifier(identifier));

    // A table alias, given as a regular expression: Npgsql leaves the lower-case aliases EF generates unquoted.
    private static string Alias(string pattern)
    {
        if (TestProviders.IsPostgreSql)
        {
            return pattern;
        }

        var quoted = SqlPatterns.Identifier("x");
        return Regex.Escape(quoted[..1]) + pattern + Regex.Escape(quoted[^1..]);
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
        services.AddSingleton(SalesModel.Build(customer: customer, extra: b => b.CallerContext<Tenant, TenantContext>()));
        services.AddInProcessApi<SalesContext>();
        _provider = services.BuildServiceProvider();
        return _provider.GetRequiredService<IApi<SalesContext>>().For(User).With(new Tenant(1));
    }
}
