using System.Linq.Expressions;
using System.Security.Claims;
using LittleMonkeyGene.Core.Tests.Ledger;
using LittleMonkeyGene.Core.Tests.Sales;
using LittleMonkeyGene.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace LittleMonkeyGene.Core.Tests;

public class GuardOrderingTests
{
    [Fact]
    public async Task Hidden_reference_sorts_last_and_reveals_nothing()
    {
        // O4's customer is missing, so its key is NULL, which sorts first ascending on every provider; then Ann 30 (1)
        // and Cid 50 (3); Bob is hidden (2) and sorts last. Unguarded, 2 (Bob, 40) would sit between 1 and 3.
        (await Ordered(o => o.Customer!.Age)).Should().Equal(4, 1, 3, 2);
    }

    [Fact]
    public async Task Nulls_sort_first_ascending_and_last_descending()
    {
        // O4 has no customer, so its CustomerId is NULL. PostgreSQL alone sorts NULL last ascending by itself.
        (await Ordered(o => o.CustomerId)).Should().Equal(4, 1, 2, 3);
        (await Ordered(o => o.CustomerId, descending: true)).Should().Equal(3, 2, 1, 4);
    }

    [Fact]
    public async Task Hidden_reference_sorts_last_descending_too()
    {
        // Descending, the visible values come first, largest first: Cid 50 (3), Ann 30 (1); then O4, whose missing
        // customer gives NULL, which sorts last descending among the visible rows; Bob is hidden (2) and still last.
        // It discriminates on PostgreSQL only: SQLite and SQL Server put NULL last descending without the null rank.
        (await Ordered(o => o.Customer!.Age, descending: true)).Should().Equal(3, 1, 4, 2);
    }

    [Fact]
    public async Task String_key_is_guarded()
        => (await Ordered(o => o.Customer!.Name)).Should().Equal(4, 1, 3, 2);

    [Fact]
    public async Task Chain_key_guards_every_hop()
    {
        // Ann's address (1) is visible; Cid is visible but his address (3, tenant 2) is hidden; Bob is hidden; O4 has
        // no customer. Unguarded: 4, 3, 2, 1. Guarding only the customer: 4, 3, 1, 2.
        (await Ordered(o => -o.Customer!.Address!.Id)).Should().Equal(4, 1, 2, 3);
    }

    [Fact]
    public async Task Object_typed_key_keeps_its_declared_type()
    {
        // C# adds no Convert for a reference conversion, so the body is a string under an object-typed key.
        Expression<Func<Order, object>> name = o => o.Customer!.Name;
        (await Ordered(name)).Should().Equal(4, 1, 3, 2);

        // Here C# does add a Convert, which boxes the int; it must end up around the guard's condition.
        Expression<Func<Order, object>> age = o => o.Customer!.Age;
        (await Ordered(age)).Should().Equal(4, 1, 3, 2);
    }

    [Fact]
    public async Task Key_whose_body_is_a_sequence_is_refused()
    {
        await using var fixture = new Fixture();
        Expression<Func<Order, IEnumerable<int>>> key = o => o.Lines.Select(l => l.Quantity);
        fixture.Session.Add(key, []);
        (await fixture.Session.PrepareAsync(TestContext.Current.CancellationToken)).Should().BeNull();

        var guarding = () => fixture.Session.GuardKey(key, []);

        guarding.Should().Throw<NotSupportedException>().WithMessage($"'{key.Body}'*ordering key*single value*");
    }

    [Fact]
    public async Task Key_without_references_has_no_visibility_rank()
    {
        await using var fixture = new Fixture();
        Expression<Func<Order, OrderStatus>> key = o => o.Status;
        fixture.Session.Add(key, []);
        (await fixture.Session.PrepareAsync(TestContext.Current.CancellationToken)).Should().BeNull();

        var guarded = fixture.Session.GuardKey(key, []);

        guarded.Visible.Should().BeNull();
        guarded.Rank.Should().BeNull();
        guarded.NullRank.Should().BeNull(); // a non-nullable value read without a reference adds no ORDER BY term
        guarded.KeyBody(typeof(OrderStatus)).Should().BeSameAs(key.Body);
    }

    [Fact]
    public async Task Collection_in_key_is_filtered()
        => (await Ordered(o => o.Lines.Count())).Should().Equal(2, 4, 1, 3); // counts: O2 0 (Drill hidden), O4 0, O1 1, O3 1 (Secret hidden)

    [Fact]
    public async Task Guarded_ordering_is_one_query()
    {
        var run = await Run(o => o.Customer!.Name);
        run.Ids.Should().Equal(4, 1, 3, 2);
        run.Commands.Should().ContainSingle();
    }

    [Fact]
    public async Task Key_order_follows_primary_key()
    {
        using var db = SalesDb.CreateSeeded();
        var commands = new List<string>();
        await using var context = db.NewContext(commands.Add);

        var ids = await KeyOrdering.OrderByKey(context.Orders, ["Id"])
            .Skip(1)
            .Take(2)
            .Select(o => o.Id)
            .ToListAsync(TestContext.Current.CancellationToken);

        ids.Should().Equal(2, 3);
        commands.Should().ContainSingle();
    }

    [Fact]
    public async Task Key_order_follows_every_key_name()
    {
        using var db = SalesDb.CreateSeeded();
        await using var context = db.NewContext();

        var ids = await KeyOrdering.ThenByKey(context.Orders.OrderByDescending(o => o.Status), ["Id"])
            .Select(o => o.Id)
            .ToListAsync(TestContext.Current.CancellationToken);
        var byTwoNames = await KeyOrdering.OrderByKey(context.Orders, ["Status", "Id"])
            .Select(o => o.Id)
            .ToListAsync(TestContext.Current.CancellationToken);

        ids.Should().Equal(3, 1, 2, 4);
        byTwoNames.Should().Equal(1, 2, 4, 3);
    }

    [Fact]
    public async Task Key_whose_body_is_an_entity_or_a_collection_is_refused()
    {
        await using var fixture = new Fixture();
        Expression<Func<Order, Customer?>> reference = o => o.Customer;
        Expression<Func<Order, List<OrderLine>>> collection = o => o.Lines;
        Expression<Func<Order, Order>> root = o => o;
        fixture.Session.Add(reference, []);
        fixture.Session.Add(collection, []);
        fixture.Session.Add(root, []);
        (await fixture.Session.PrepareAsync(TestContext.Current.CancellationToken)).Should().BeNull();

        foreach (LambdaExpression key in new LambdaExpression[] { reference, collection, root })
        {
            var guarding = () => fixture.Session.GuardKey(key, []);
            guarding.Should().Throw<NotSupportedException>().WithMessage($"'{key.Body}'*ordering key*");
        }
    }

    [Fact]
    public async Task Guarding_after_a_denial_throws()
    {
        await using var fixture = new Fixture(customer: c => c.Authorize<DenyCustomers>());
        Expression<Func<Order, bool>> predicate = o => o.Customer!.Name == "Bob";
        Expression<Func<Order, string>> key = o => o.Customer!.Name;
        fixture.Session.Add(predicate, []);
        fixture.Session.Add(key, []);
        (await fixture.Session.PrepareAsync(TestContext.Current.CancellationToken)).Should().NotBeNull();

        var guardingPredicate = () => fixture.Session.GuardPredicate(predicate, []);
        var guardingKey = () => fixture.Session.GuardKey(key, []);

        guardingPredicate.Should().Throw<InvalidOperationException>().WithMessage("*denied*do not build the query*");
        guardingKey.Should().Throw<InvalidOperationException>().WithMessage("*denied*do not build the query*");
    }

    [Fact]
    public async Task Guarding_a_key_before_prepare_throws()
    {
        await using var fixture = new Fixture();
        Expression<Func<Order, int>> key = o => o.Id;
        fixture.Session.Add(key, []);
        var guarding = () => fixture.Session.GuardKey(key, []);
        guarding.Should().Throw<InvalidOperationException>().WithMessage("*must be prepared*");
    }

    [Fact]
    public async Task Null_rank_follows_the_model()
    {
        await using var fixture = new Fixture();
        LambdaExpression[] required =
        [
            (Expression<Func<Customer, string>>)(c => c.Name),
            (Expression<Func<Customer, int>>)(c => c.Id),
            (Expression<Func<OrderLine, OrderStatus>>)(l => l.Order.Status),
            (Expression<Func<OrderLine, int>>)(l => l.Order.Id),
            (Expression<Func<Order, int>>)(o => o.Lines.Count()),
            (Expression<Func<Order, int>>)(o => o.Lines.Sum(l => l.Quantity)),
            (Expression<Func<Order, bool>>)(o => o.Lines.Any(l => l.Quantity > Math.Max(1, 2))),
        ];
        LambdaExpression[] nullable =
        [
            (Expression<Func<Order, int?>>)(o => o.CustomerId),
            (Expression<Func<Order, int>>)(o => o.Customer!.Age),
            (Expression<Func<Order, string>>)(o => o.Customer!.Name),
            (Expression<Func<OrderLine, int>>)(l => l.Order.Customer!.Age),
            (Expression<Func<OrderLine, int?>>)(l => l.Order.CustomerId),
            (Expression<Func<Customer, string>>)(c => c.Contact!.Phone),
            (Expression<Func<Customer, string>>)(c => c.Name + "!"),
            (Expression<Func<Order, int>>)(o => o.Lines.Max(l => l.Quantity)),
            (Expression<Func<Order, int>>)(o => o.Lines.Min(l => l.Quantity)),
            (Expression<Func<Order, double>>)(o => o.Lines.Average(l => l.Quantity)),
            (Expression<Func<Order, int>>)(o => o.Lines.Select(l => l.Quantity).Max()),
        ];
        foreach (var key in required.Concat(nullable))
        {
            fixture.Session.Add(key, []);
        }

        (await fixture.Session.PrepareAsync(TestContext.Current.CancellationToken)).Should().BeNull();

        foreach (var key in required)
        {
            fixture.Session.GuardKey(key, []).NullRank.Should().BeNull("{0} cannot be null in the database", key);
        }

        foreach (var key in nullable)
        {
            fixture.Session.GuardKey(key, []).NullRank.Should().NotBeNull("{0} can be null in the database", key);
        }
    }

    [Fact]
    public async Task Aggregate_over_an_empty_collection_sorts_as_null()
    {
        // The largest visible quantity: O1 1, O3 2 (Secret hidden); O2 (Drill hidden) and O4 have no visible line, so
        // MAX is NULL there. PostgreSQL alone would sort those last ascending without the null rank.
        (await Ordered(o => o.Lines.Max(l => l.Quantity))).Should().Equal(2, 4, 1, 3);
        (await Ordered(o => o.Lines.Max(l => l.Quantity), descending: true)).Should().Equal(3, 1, 2, 4);
    }

    [Fact]
    public async Task Cast_to_a_derived_type_is_refused()
    {
        // Pinned because a cast would need a null rank: Rate is NULL in the rows of plain accounts. Allowing casts of
        // entities means teaching MissableReferenceFinder about them first.
        using var ledger = LedgerDb.CreateSeeded();
        var services = new ServiceCollection();
        services.AddScoped(_ => ledger.NewContext());
        services.AddSingleton(new ApiModelBuilder().Entity<Account>("Accounts", _ => { }).Build());
        services.AddInProcessApi<LedgerContext>();
        await using var provider = services.BuildServiceProvider();
        var accounts = provider.GetRequiredService<IApi<LedgerContext>>().For(new ClaimsPrincipal()).Query<Account>();

        var ordering = () => accounts.OrderBy(a => ((SavingsAccount)a).Rate).ToListAsync(TestContext.Current.CancellationToken);

        (await ordering.Should().ThrowAsync<NotSupportedException>()).WithMessage("'Convert(a, SavingsAccount)' is not supported*");
    }

    [Fact]
    public async Task Required_string_key_adds_no_null_term()
    {
        // Paged, because Entity Framework Core folds the IS NULL of a required column away in an unpaged query, so
        // only a paged one shows whether the term was added.
        var sql = await OrderBySql(c => c.Customers, (Customer c) => c.Name, paged: true);

        sql.Should().NotContain("IS NULL", "a required column cannot be null, so its null rank would only keep an index from serving the sort");
        sql.Should().MatchRegex($@"^ORDER BY {Column("c", "Name")}, {Column("c", "Id")}");
    }

    [Fact]
    public async Task Primary_key_tie_breaker_adds_no_null_term()
    {
        // The key ends every ordering that picks rows; ordered as a key of its own, it adds no null rank either.
        var sql = await OrderBySql(c => c.Customers, (Customer c) => c.Id);
        var paged = await PagedOrderBySql();

        sql.Should().NotContain("IS NULL");
        paged.Should().NotContain("IS NULL");
        paged.Should().MatchRegex($@"^ORDER BY {Column("c", "Name")}, {Column("c", "Id")}");
    }

    [Fact]
    public async Task Nullable_key_and_key_through_an_optional_reference_keep_the_null_term()
    {
        var nullable = await OrderBySql(c => c.Orders, (Order o) => o.CustomerId);
        var throughOptional = await OrderBySql(c => c.Orders, (Order o) => o.Customer!.Age);
        var stringThroughOptional = await OrderBySql(c => c.Orders, (Order o) => o.Customer!.Name);

        nullable.Should().MatchRegex($@"^ORDER BY CASE\s+WHEN {Column("o", "CustomerId")} IS NULL THEN 0\s+ELSE 1\s+END");
        throughOptional.Should().MatchRegex(@"(?s)^ORDER BY CASE\s+WHEN .* IS NULL THEN 0\s+ELSE 1\s+END.*IS NULL");
        stringThroughOptional.Should().MatchRegex(@"(?s)^ORDER BY CASE\s+WHEN .* IS NULL THEN 0\s+ELSE 1\s+END.*IS NULL");
    }

    [Fact]
    public async Task Key_through_a_required_reference_adds_no_null_term()
    {
        // Every line has its order (OrderId is not nullable), and orders have no filters, so there is no rank at all.
        Expression<Func<OrderLine, OrderStatus>> statusKey = l => l.Order.Status;
        Expression<Func<OrderLine, int>> idKey = l => l.Order.Id;
        var status = await OrderBySql(c => c.OrderLines, statusKey);
        var id = await OrderBySql(c => c.OrderLines, idKey);

        status.Should().NotContain("IS NULL").And.NotContain("CASE");
        id.Should().NotContain("IS NULL").And.NotContain("CASE");

        // Entity Framework Core folds the boxed null test of a value read through an inner join, paged or not, so the
        // SQL alone would not show the term coming back; the guarded key does.
        await using var fixture = new Fixture();
        fixture.Session.Add(statusKey, []);
        fixture.Session.Add(idKey, []);
        (await fixture.Session.PrepareAsync(TestContext.Current.CancellationToken)).Should().BeNull();
        fixture.Session.GuardKey(statusKey, []).NullRank.Should().BeNull();
        fixture.Session.GuardKey(idKey, []).NullRank.Should().BeNull();
    }

    [Fact]
    public async Task Key_through_a_required_reference_orders_its_rows()
    {
        // Lines of tenant 1: 1 (order 1), 2 (order 2), 4 (order 3), by order id descending then line id.
        var services = new ServiceCollection();
        services.AddScoped(_ => new CurrentTenant { Id = 1 });
        services.AddScoped<TenantFilter>();
        await using var provider = services.BuildServiceProvider();
        await using var scope = provider.CreateAsyncScope();
        using var db = SalesDb.CreateSeeded();
        await using var context = db.NewContext();
        var session = new GuardSession(SalesModel.Build(), new OperationScope(scope.ServiceProvider, context, new ClaimsPrincipal()));
        Expression<Func<OrderLine, int>> key = l => l.Order.Id;
        session.Touch(typeof(OrderLine));
        session.Add(key, []);
        (await session.PrepareAsync(TestContext.Current.CancellationToken)).Should().BeNull();

        var guarded = session.GuardKey(key, []);
        var ordered = (IOrderedQueryable<OrderLine>)new QueryStep<OrderLine>.Ordering<int>(key, descending: true, then: false)
            .Apply(context.OrderLines, session, []);
        var expected = await context.OrderLines.OrderByDescending(l => l.OrderId).ThenBy(l => l.Id).Select(l => l.Id)
            .ToListAsync(TestContext.Current.CancellationToken);

        guarded.NullRank.Should().BeNull();
        (await ordered.ThenBy(l => l.Id).Select(l => l.Id).ToListAsync(TestContext.Current.CancellationToken))
            .Should().Equal(expected).And.NotBeEmpty();
    }

    private static string Column(string table, string column)
        => SqlPatterns.IdentifierPattern(table) + @"\." + SqlPatterns.IdentifierPattern(column);

    /// <summary>
    /// Applies one guarded key to a set of tenant 1 through the typed ordering step and gives the ORDER BY clause of
    /// the query it runs, from <c>ORDER BY</c> to the end of the command; <paramref name="paged"/> runs it through
    /// <c>Skip</c> and <c>Take</c>.
    /// </summary>
    private static async Task<string> OrderBySql<TEntity, TKey>(
        Func<SalesContext, IQueryable<TEntity>> set, Expression<Func<TEntity, TKey>> key, bool paged = false)
        where TEntity : class
    {
        var services = new ServiceCollection();
        services.AddScoped(_ => new CurrentTenant { Id = 1 });
        services.AddScoped<TenantFilter>();
        await using var provider = services.BuildServiceProvider();
        await using var scope = provider.CreateAsyncScope();
        using var db = SalesDb.CreateSeeded();
        var commands = new List<string>();
        await using var context = db.NewContext(commands.Add);
        var session = new GuardSession(SalesModel.Build(), new OperationScope(scope.ServiceProvider, context, new ClaimsPrincipal()));
        session.Touch(typeof(TEntity));
        session.Add(key, []);
        (await session.PrepareAsync(TestContext.Current.CancellationToken)).Should().BeNull();

        var ordered = (IOrderedQueryable<TEntity>)new QueryStep<TEntity>.Ordering<TKey>(key, descending: false, then: false)
            .Apply(set(context), session, []);
        var byKey = KeyOrdering.ThenByKey(ordered, ["Id"]);
        await (paged ? byKey.Skip(1).Take(2) : byKey).ToListAsync(TestContext.Current.CancellationToken);
        var sql = commands.Should().ContainSingle().Subject;
        return sql[sql.IndexOf("ORDER BY", StringComparison.Ordinal)..];
    }

    /// <summary>
    /// Gives the ORDER BY clause of a page of customers ordered by name through the public API, which ends the
    /// ordering with the primary key.
    /// </summary>
    private static async Task<string> PagedOrderBySql()
    {
        var services = new ServiceCollection();
        services.AddScoped(_ => new CurrentTenant { Id = 1 });
        services.AddScoped<TenantFilter>();
        await using var provider = services.BuildServiceProvider();
        await using var scope = provider.CreateAsyncScope();
        using var db = SalesDb.CreateSeeded();
        var commands = new List<string>();
        await using var context = db.NewContext(commands.Add);
        var session = new GuardSession(SalesModel.Build(), new OperationScope(scope.ServiceProvider, context, new ClaimsPrincipal()));
        Expression<Func<Customer, string>> key = c => c.Name;
        session.Touch(typeof(Customer));
        session.Add(key, []);
        (await session.PrepareAsync(TestContext.Current.CancellationToken)).Should().BeNull();

        var ordered = (IOrderedQueryable<Customer>)new QueryStep<Customer>.Ordering<string>(key, descending: false, then: false)
            .Apply(context.Customers, session, []);
        await KeyOrdering.ThenByKey(ordered, ["Id"]).Skip(1).Take(1).ToListAsync(TestContext.Current.CancellationToken);
        var sql = commands.Should().ContainSingle().Subject;
        return sql[sql.IndexOf("ORDER BY", StringComparison.Ordinal)..];
    }

    private static async Task<int[]> Ordered<TKey>(Expression<Func<Order, TKey>> key, bool descending = false)
        => (await Run(key, descending)).Ids;

    /// <summary>
    /// Applies one guarded key to the orders of tenant 1 through the typed ordering step (by Rank, NullRank and
    /// KeyBody), then orders by id so that ties are deterministic.
    /// </summary>
    private static async Task<Outcome> Run<TKey>(Expression<Func<Order, TKey>> key, bool descending = false)
    {
        var services = new ServiceCollection();
        services.AddScoped(_ => new CurrentTenant { Id = 1 });
        services.AddScoped<TenantFilter>();
        await using var provider = services.BuildServiceProvider();
        await using var scope = provider.CreateAsyncScope();
        using var db = SalesDb.CreateSeeded();
        var commands = new List<string>();
        await using var context = db.NewContext(commands.Add);
        var session = new GuardSession(SalesModel.Build(), new OperationScope(scope.ServiceProvider, context, new ClaimsPrincipal()));
        session.Touch(typeof(Order));
        session.Add(key, []);
        (await session.PrepareAsync(TestContext.Current.CancellationToken)).Should().BeNull();

        var ordered = (IOrderedQueryable<Order>)new QueryStep<Order>.Ordering<TKey>(key, descending, then: false)
            .Apply(context.Orders, session, []);

        var ids = await ordered.ThenBy(o => o.Id).Select(o => o.Id).ToListAsync(TestContext.Current.CancellationToken);
        return new Outcome([.. ids], commands);
    }

    private sealed record Outcome(int[] Ids, List<string> Commands);

    private sealed class Fixture : IAsyncDisposable
    {
        private readonly ServiceProvider _provider;
        private readonly AsyncServiceScope _scope;
        private readonly SalesContext _context;

        public Fixture(Action<EntityBuilder<Customer>>? customer = null)
        {
            var services = new ServiceCollection();
            services.AddScoped(_ => new CurrentTenant { Id = 1 });
            services.AddScoped<TenantFilter>();
            services.AddScoped<DenyCustomers>();
            _provider = services.BuildServiceProvider();
            _scope = _provider.CreateAsyncScope();

            // Model only: no query reaches the database, so the provider does not matter.
            _context = new SalesContext(new DbContextOptionsBuilder<SalesContext>().UseSqlite("DataSource=:memory:").Options);
            Session = new GuardSession(
                SalesModel.Build(customer: customer),
                new OperationScope(_scope.ServiceProvider, _context, new ClaimsPrincipal()));
        }

        public GuardSession Session { get; }

        public async ValueTask DisposeAsync()
        {
            await _context.DisposeAsync();
            await _scope.DisposeAsync();
            await _provider.DisposeAsync();
        }
    }
}
