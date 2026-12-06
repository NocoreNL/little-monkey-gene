using System.Linq.Expressions;
using System.Security.Claims;
using LittleMonkeyGene.Core.Tests.Sales;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace LittleMonkeyGene.Core.Tests;

public class GuardPredicateTests
{
    [Fact]
    public async Task Hidden_reference_does_not_match() // unguarded: [2]
        => (await Ids(o => o.Customer!.Name == "Bob")).Should().BeEmpty();

    [Fact]
    public async Task Hidden_reference_behaves_as_missing_under_negation()
        => (await Ids(o => !(o.Customer!.Name == "Bob"))).Should().Equal(1, 2, 3, 4);

    [Fact]
    public async Task Missing_reference_keeps_ef_semantics()
        => (await Ids(o => o.Customer!.Name != "Bob")).Should().Equal(1, 3, 4);

    [Fact]
    public async Task Null_check_treats_hidden_as_null()
    {
        (await Ids(o => o.Customer == null)).Should().Equal(2, 4);
        (await Ids(o => o.Customer != null)).Should().Equal(1, 3);
    }

    [Fact]
    public async Task Chain_guards_every_hop() // unguarded: [2, 3]
        => (await Ids(o => o.Customer!.Address!.City == "Berlin")).Should().BeEmpty();

    [Fact]
    public async Task Value_type_member_is_guarded() // unguarded: [2, 3]
        => (await Ids(o => o.Customer!.Age > 35)).Should().Equal(3);

    [Fact]
    public async Task Captured_value_and_string_method_are_guarded()
    {
        var prefix = "B";
        (await Ids(o => o.Customer!.Name.StartsWith(prefix))).Should().BeEmpty();
    }

    [Fact]
    public async Task Collection_is_filtered_inside_any() // unguarded: [3]
        => (await Ids(o => o.Lines.Any(l => l.ProductName == "Secret"))).Should().BeEmpty();

    [Fact]
    public async Task Collection_is_filtered_inside_count() // unguarded: [1, 2]
        => (await Ids(o => o.Lines.Count() == 1)).Should().Equal(1, 3);

    [Fact]
    public async Task Collection_reached_through_a_visible_reference_is_filtered() // unguarded: [3]
        => (await Ids(o => o.Customer!.Orders.Any(x => x.Lines.Any(l => l.ProductName == "Secret")))).Should().BeEmpty();

    [Fact]
    public async Task Collection_reached_through_a_reference_matches_visible_rows()
        => (await Ids(o => o.Customer!.Orders.Any(x => x.Lines.Any(l => l.ProductName == "Saw")))).Should().Equal(3);

    [Fact]
    public async Task Reference_inside_nested_lambda_is_guarded()
        => (await Ids(o => o.Lines.Any(l => l.Order.Customer!.Name == "Bob"))).Should().BeEmpty();

    [Fact]
    public async Task Other_tenant_sees_its_own()
        => (await Ids(o => o.Customer!.Name == "Bob", tenant: 2)).Should().Equal(2);

    [Fact]
    public async Task Denied_type_inside_lambda_rejects_the_operation()
    {
        var run = await Run(o => o.Customer!.Name == "Bob", customer: c => c.Authorize<DenyCustomers>());
        run.Problem.Should().NotBeNull();
        run.Problem!.Kind.Should().Be(ProblemKind.Forbidden);
        run.Ids.Should().BeEmpty();
    }

    [Fact]
    public async Task Type_not_touched_is_not_authorized()
    {
        var run = await Run(o => o.Status == OrderStatus.Open, customer: c => c.Authorize<DenyCustomers>());
        run.Problem.Should().BeNull();
        run.Ids.Should().Equal(1, 2, 4);
    }

    [Fact]
    public async Task Scoped_filter_follows_the_place()
    {
        // The root-only filter would hide Berlin; it does not apply to an address reached through a customer.
        (await Ids(o => o.Customer!.Address!.City == "Berlin", tenant: 2, scopedAddressFilters: true)).Should().Equal(2);

        // The filter scoped to Customer.Address does apply there.
        (await Ids(o => o.Customer!.Address!.City == "Amsterdam", scopedAddressFilters: true)).Should().BeEmpty();
    }

    [Fact]
    public async Task Filter_is_collected_once_per_place()
    {
        var run = await Run(
            o => o.Customer!.Name == "a" || o.Customer!.Age > 1 || o.Lines.Any(l => l.Order.Customer!.Age > 1),
            customer: c => c.Filter<RecordingCustomerFilter>());
        run.Problem.Should().BeNull();
        run.Events.Should().BeEquivalentTo(["filter Customer", "filter Lines/Order/Customer"]);
    }

    [Fact]
    public async Task Guarded_predicate_is_one_query()
    {
        var run = await Run(o => o.Customer!.Address!.City == "Amsterdam" || o.Lines.Any(l => l.Order.Customer!.Age > 1));
        run.Problem.Should().BeNull();
        run.Ids.Should().Equal(1, 3);
        run.Commands.Should().ContainSingle();
    }

    [Fact]
    public async Task Filter_that_navigates_is_inlined_once()
        => (await Ids(o => o.Customer!.Name == "Cid", customer: c => c.Filter<OpenOrdersOnlyCustomerFilter>())).Should().BeEmpty();

    [Fact]
    public async Task Null_check_on_a_chain_guards_its_prefix()
    {
        // Bob is hidden, so his address is as good as missing; Cid is visible but his address is not.
        (await Ids(o => o.Customer!.Address == null)).Should().Equal(2, 3, 4);
        (await Ids(o => o.Customer!.Address != null)).Should().Equal(1);
    }

    [Fact]
    public async Task Repeated_reference_in_an_atom_is_guarded_once()
    {
        var guarded = await Guarded(o => o.Customer!.Age > 35 && o.Customer!.Name.Length > o.Customer!.Age);
        guarded.ToString().Split("TenantId").Should().HaveCount(3, "each of the two atoms has one guard");
    }

    [Fact]
    public async Task References_at_one_place_through_different_parameters_are_each_guarded()
    {
        // a and b range over the same collection, so a.Order.Customer and b.Order.Customer share a place but
        // can be different rows: each needs its own guard.
        var guarded = await Guarded(o => o.Lines.Any(a => o.Lines.Any(b => a.Order.Customer!.Age > b.Order.Customer!.Age)));
        var text = guarded.ToString();
        text.Should().Contain("(a.Order.Customer == null)").And.Contain("(b.Order.Customer == null)");
    }

    [Fact]
    public async Task Guarding_a_lambda_that_was_not_added_throws()
    {
        var guarding = () => Guarded(o => o.Customer!.Name == "x", add: o => o.Status == OrderStatus.Open);
        await guarding.Should().ThrowAsync<InvalidOperationException>().WithMessage("*Customer*not collected*");
    }

    [Fact]
    public async Task Guarding_before_prepare_throws()
    {
        var guarding = () => Guarded(o => o.Status == OrderStatus.Open, prepare: false);
        await guarding.Should().ThrowAsync<InvalidOperationException>().WithMessage("*must be prepared*");
    }

    [Fact]
    public async Task Adding_after_prepare_throws()
    {
        await using var fixture = new Fixture();
        await fixture.Session.PrepareAsync(TestContext.Current.CancellationToken);
        var adding = () => fixture.Session.Add((Expression<Func<Order, bool>>)(o => o.Id == 1), []);
        adding.Should().Throw<InvalidOperationException>().WithMessage("*already prepared*");
    }

    [Fact]
    public async Task Selector_cannot_be_guarded_as_a_predicate()
    {
        await using var fixture = new Fixture();
        Expression<Func<Order, int>> selector = o => o.Id;
        fixture.Session.Add(selector, []);
        await fixture.Session.PrepareAsync(TestContext.Current.CancellationToken);
        var guarding = () => fixture.Session.GuardPredicate(selector, []);
        guarding.Should().Throw<NotSupportedException>().WithMessage("*only a predicate*");
    }

    private static async Task<int[]> Ids(
        Expression<Func<Order, bool>> where,
        int tenant = 1,
        bool scopedAddressFilters = false,
        Action<EntityBuilder<Customer>>? customer = null)
    {
        var run = await Run(where, tenant, scopedAddressFilters, customer);
        run.Problem.Should().BeNull();
        return run.Ids;
    }

    private static async Task<Outcome> Run(
        Expression<Func<Order, bool>> where,
        int tenant = 1,
        bool scopedAddressFilters = false,
        Action<EntityBuilder<Customer>>? customer = null)
    {
        var services = new ServiceCollection();
        services.AddScoped(_ => new CurrentTenant { Id = tenant });
        services.AddScoped<HookRecorder>();
        services.AddScoped<TenantFilter>();
        services.AddScoped<DenyCustomers>();
        services.AddScoped<RecordingCustomerFilter>();
        services.AddScoped<RootOnlyAddressFilter>();
        services.AddScoped<CustomerAddressFilter>();
        services.AddScoped<OpenOrdersOnlyCustomerFilter>();

        await using var provider = services.BuildServiceProvider();
        await using var scope = provider.CreateAsyncScope();
        using var db = SalesDb.CreateSeeded();
        var commands = new List<string>();
        await using var context = db.NewContext(commands.Add);
        var operation = new OperationScope(scope.ServiceProvider, context, new ClaimsPrincipal());
        var session = new GuardSession(SalesModel.Build(scopedAddressFilters, customer), operation);
        session.Touch(typeof(Order));
        session.Add(where, []);
        var events = scope.ServiceProvider.GetRequiredService<HookRecorder>().Events;
        var problem = await session.PrepareAsync(TestContext.Current.CancellationToken);
        if (problem is not null)
        {
            return new Outcome(problem, [], events, commands);
        }

        var ids = await context.Orders
            .Where(session.GuardPredicate(where, []))
            .Select(o => o.Id)
            .ToListAsync(TestContext.Current.CancellationToken);
        return new Outcome(null, [.. ids.Order()], events, commands);
    }

    private static async Task<Expression<Func<Order, bool>>> Guarded(
        Expression<Func<Order, bool>> where,
        Expression<Func<Order, bool>>? add = null,
        bool prepare = true)
    {
        await using var fixture = new Fixture();
        fixture.Session.Add(add ?? where, []);
        if (prepare)
        {
            (await fixture.Session.PrepareAsync(TestContext.Current.CancellationToken)).Should().BeNull();
        }

        return fixture.Session.GuardPredicate(where, []);
    }

    private sealed record Outcome(Problem? Problem, int[] Ids, List<string> Events, List<string> Commands);

    private sealed class Fixture : IAsyncDisposable
    {
        private readonly ServiceProvider _provider;
        private readonly AsyncServiceScope _scope;
        private readonly SalesContext _context;

        public Fixture()
        {
            var services = new ServiceCollection();
            services.AddScoped(_ => new CurrentTenant { Id = 1 });
            services.AddScoped<TenantFilter>();
            _provider = services.BuildServiceProvider();
            _scope = _provider.CreateAsyncScope();

            // Model only: no query reaches the database, so the provider does not matter.
            _context = new SalesContext(new DbContextOptionsBuilder<SalesContext>().UseSqlite("DataSource=:memory:").Options);
            Session = new GuardSession(SalesModel.Build(), new OperationScope(_scope.ServiceProvider, _context, new ClaimsPrincipal()));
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
