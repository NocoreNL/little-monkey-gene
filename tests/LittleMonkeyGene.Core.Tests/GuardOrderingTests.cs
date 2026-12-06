using System.Linq.Expressions;
using System.Security.Claims;
using LittleMonkeyGene.Core.Tests.Sales;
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
