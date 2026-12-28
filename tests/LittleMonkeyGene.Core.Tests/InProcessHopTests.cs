using System.Security.Claims;
using LittleMonkeyGene.Core.Tests.Sales;
using LittleMonkeyGene.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace LittleMonkeyGene.Core.Tests;

public sealed class InProcessHopTests : IDisposable
{
    private static readonly ClaimsPrincipal User = new(new ClaimsIdentity([new Claim("sub", "user")], "test"));

    private ServiceProvider? _provider;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private SalesDb Db { get; } = SalesDb.CreateSeeded();

    private HookRecorder Recorder { get; } = new();

    [Fact]
    public async Task Reference_hop_gives_one_per_parent_without_nulls()
        => (await Names(q => q.Query<Order>().Select(o => o.Customer))) // tenant 1: O1 Ann, O3 Cid; O2 hidden, O4 missing
            .Should().Equal("Ann", "Cid");

    [Fact]
    public async Task Reference_hop_keeps_duplicates()
    {
        await AddAsync(new Order { Id = 5, CustomerId = 1, Status = OrderStatus.Open });

        (await Names(q => q.Query<Order>().Where(o => o.Status == OrderStatus.Open).Select(o => o.Customer)))
            .Should().Equal("Ann", "Ann");
    }

    [Fact]
    public async Task Collection_hop_is_filtered_at_its_place()
        => (await Products(q => q.Query<Order>().Where(o => o.Id == 3).SelectMany(o => o.Lines)))
            .Should().Equal("Saw");

    [Fact]
    public async Task Where_after_hop_is_guarded_at_the_hop_path()
    {
        // A tenant 1 line on Bob's order: visible itself, but the customer it reaches is hidden.
        await AddAsync(new OrderLine { Id = 5, OrderId = 2, ProductName = "Nail", Quantity = 1, TenantId = 1 });
        var api = Api(customer: c => c.Filter<RecordingCustomerFilter>());

        var result = await api.For(User).With(new Tenant(1)).Query<Order>()
            .SelectMany(o => o.Lines).Where(l => l.Order.Customer!.Name == "Bob").ToListAsync(Ct);

        result.Value.Should().BeEmpty();
        Recorder.Events.Should().Equal("filter Lines/Order/Customer");
    }

    [Fact]
    public async Task Hop_target_filters_see_the_hop_path()
    {
        var api = Api(customer: c => c.Filter<RecordingCustomerFilter>());

        var result = await api.For(User).With(new Tenant(1)).Query<Order>().Select(o => o.Customer).ToListAsync(Ct);

        result.IsSuccess.Should().BeTrue();
        Recorder.Events.Should().Equal("filter Customer");
    }

    [Fact]
    public async Task Hop_target_filters_are_collected_once_per_place()
    {
        var api = Api(customer: c => c.Filter<RecordingCustomerFilter>());

        var result = await api.For(User).With(new Tenant(1)).Query<Order>()
            .Where(o => o.Customer!.Name != "x").Select(o => o.Customer).ToListAsync(Ct);

        result.Value.Select(c => c.Name).Order().Should().Equal("Ann", "Cid");
        Recorder.Events.Should().Equal("filter Customer");
    }

    [Fact]
    public async Task Parent_filters_apply_before_the_hop()
        => (await Names(q => q.Query<Order>().Where(o => o.Status == OrderStatus.Closed).Select(o => o.Customer)))
            .Should().Equal("Cid");

    [Fact]
    public async Task Hop_target_is_authorized()
    {
        var result = await Api(customer: c => c.Authorize<DenyCustomers>()).For(User).With(new Tenant(1))
            .Query<Order>().Select(o => o.Customer).ToListAsync(Ct);

        result.IsSuccess.Should().BeFalse();
        result.Problem!.Kind.Should().Be(ProblemKind.Forbidden);
    }

    [Fact]
    public async Task Ordering_and_paging_apply_after_the_hop()
    {
        var result = await Api().For(User).With(new Tenant(1)).Query<Order>()
            .SelectMany(o => o.Lines).OrderByDescending(l => l.ProductName).Skip(1).Take(1).ToListAsync(Ct);

        result.Value.Select(l => l.ProductName).Should().Equal("Hammer"); // Saw, Hammer
    }

    [Fact]
    public async Task Count_after_hop_counts_targets()
        => (await Api().For(User).With(new Tenant(1)).Query<Order>().Select(o => o.Customer).CountAsync(Ct))
            .Value.Should().Be(2);

    [Fact]
    public async Task Second_hop_places_filters_at_each_place()
    {
        // A tenant 1 line on Bob's order: visible itself, only Bob (tenant 2) hides it.
        await AddAsync(new OrderLine { Id = 5, OrderId = 2, ProductName = "Nail", Quantity = 1, TenantId = 1 });

        var result = await Api().For(User).With(new Tenant(1)).Query<Customer>()
            .SelectMany(c => c.Orders).SelectMany(o => o.Lines).ToListAsync(Ct);

        result.Value.Select(l => l.ProductName).Order().Should().Equal("Hammer", "Saw");
    }

    [Fact]
    public async Task Keyed_middle_hop()
        => (await Products(q => q.Query<Customer>().Where(c => c.Id == 3)
            .SelectMany(c => c.Orders).Where(o => o.Id == 3).SelectMany(o => o.Lines)))
            .Should().Equal("Saw");

    [Fact]
    public async Task Hidden_middle_entity_hides_everything_beyond_it()
    {
        // Address 3 (Cid's, tenant 2) is visible itself and would leak if the middle place (Cid, tenant 1) were not filtered.
        var result = await Api().For(User).With(new Tenant(2)).Query<Order>()
            .Select(o => o.Customer).Select(c => c.Address).ToListAsync(Ct);

        result.Value.Select(a => a.Id).Should().Equal(2);
    }

    [Fact]
    public async Task Every_hop_type_is_authorized()
    {
        var result = await Api(customer: c => c.Authorize<DenyCustomers>()).For(User).With(new Tenant(1))
            .Query<OrderLine>().Select(l => l.Order).Select(o => o.Customer).ToListAsync(Ct);

        result.IsSuccess.Should().BeFalse();
        result.Problem!.Kind.Should().Be(ProblemKind.Forbidden);
    }

    [Fact]
    public async Task The_middle_hop_type_is_authorized()
    {
        var result = await Api(order: o => o.Authorize<DenyOrders>()).For(User).With(new Tenant(1))
            .Query<OrderLine>().Select(l => l.Order).Select(o => o.Customer).ToListAsync(Ct);

        result.IsSuccess.Should().BeFalse();
        result.Problem!.Kind.Should().Be(ProblemKind.Forbidden);
        result.Problem.Message.Should().Be("No orders for you");
    }

    [Fact]
    public async Task Filters_see_the_full_path_at_depth_two()
    {
        var api = Api(customer: c => c.Filter<RecordingCustomerFilter>());

        var result = await api.For(User).With(new Tenant(1)).Query<OrderLine>()
            .Select(l => l.Order).Select(o => o.Customer).ToListAsync(Ct);

        result.IsSuccess.Should().BeTrue();
        Recorder.Events.Should().Equal("filter Order/Customer");
    }

    [Fact]
    public void Hop_after_ordering_throws()
    {
        var orders = Api().For(User).Query<Order>();

        ((Action)(() => orders.OrderBy(o => o.Id).Select(o => o.Customer))).Should().Throw<InvalidOperationException>();
        ((Action)(() => orders.Take(1).SelectMany(o => o.Lines))).Should().Throw<InvalidOperationException>();
    }

    [Fact]
    public void Non_navigation_lambda_throws()
    {
        var orders = Api().For(User).Query<Order>();

        ((Action)(() => orders.Select(o => o.Customer!.Address))).Should().Throw<NotSupportedException>().WithMessage("*o.Customer.Address*");
    }

    [Fact]
    public void Unregistered_navigation_throws()
    {
        var customers = Api().For(User).Query<Customer>();

        ((Action)(() => customers.Select(c => c.Note))).Should().Throw<NotSupportedException>().WithMessage("*c.Note*");
    }

    public void Dispose()
    {
        _provider?.Dispose();
        Db.Dispose();
    }

    private async Task AddAsync(object entity)
    {
        await using var context = Db.NewContext();
        context.Add(entity);
        await context.SaveChangesAsync(Ct);
    }

    private async Task<string[]> Names(Func<ApiCaller<SalesContext>, ApiQuery<Customer>> query)
    {
        var result = await query(Api().For(User).With(new Tenant(1))).ToListAsync(Ct);
        return [.. result.Value.Select(c => c.Name).Order()];
    }

    private async Task<string[]> Products(Func<ApiCaller<SalesContext>, ApiQuery<OrderLine>> query)
    {
        var result = await query(Api().For(User).With(new Tenant(1))).ToListAsync(Ct);
        return [.. result.Value.Select(l => l.ProductName).Order()];
    }

    private IApi<SalesContext> Api(Action<EntityBuilder<Customer>>? customer = null, Action<EntityBuilder<Order>>? order = null)
    {
        if (_provider is null)
        {
            var services = new ServiceCollection();
            services.AddDbContext<SalesContext>(o => Db.Database.Use(o));
            services.AddScoped<CurrentTenant>();
            services.AddScoped<TenantFilter>();
            services.AddScoped<DenyCustomers>();
            services.AddScoped<DenyOrders>();
            services.AddScoped<RecordingCustomerFilter>();
            services.AddScoped<TenantContext>();
            services.AddSingleton(Recorder);
            services.AddTestModel<SalesContext>(SalesModel.Build(customer: customer, order: order, extra: b => b.CallerContext<Tenant, TenantContext>()));
            services.AddInProcessApi<SalesContext>();
            _provider = services.BuildServiceProvider();
        }
        else if (customer is not null || order is not null)
        {
            throw new InvalidOperationException("The provider of this test is already built; configure it in the first Api call.");
        }

        return _provider.GetRequiredService<IApi<SalesContext>>();
    }
}
