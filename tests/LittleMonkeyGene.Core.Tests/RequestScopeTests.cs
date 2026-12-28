using System.Linq.Expressions;
using System.Security.Claims;
using LittleMonkeyGene.Core.Tests.Sales;
using LittleMonkeyGene.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace LittleMonkeyGene.Core.Tests;

public sealed class RequestScopeTests : IDisposable
{
    private static readonly ClaimsPrincipal User = new(new ClaimsIdentity([new Claim("sub", "user")], "test"));

    private ServiceProvider? _provider;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private SalesDb Db { get; } = SalesDb.CreateSeeded();

    private HookRecorder Recorder { get; } = new();

    [Fact]
    public async Task Caller_context_state_is_visible_in_the_request_scope()
    {
        var provider = Build(useFactory: false);
        using var scope = provider.CreateScope();

        var result = await Caller(scope, new Tenant(1)).Query<Customer>().OrderBy(c => c.Name).ToListAsync(Ct);

        result.Value.Select(c => c.Name).Should().Equal("Ann", "Cid");
        scope.ServiceProvider.GetRequiredService<CurrentTenant>().Id.Should().Be(1);
    }

    [Fact]
    public async Task Entering_applies_the_caller_context_without_an_operation()
    {
        var provider = Build(useFactory: false);
        using var scope = provider.CreateScope();
        var caller = Caller(scope, new Tenant(1));

        await caller.EnterAsync(Ct);

        scope.ServiceProvider.GetRequiredService<CurrentTenant>().Id.Should().Be(1);
        Recorder.Events.Should().BeEmpty("no operation ran, so no filter did");

        // The caller that entered owns the scope: its operations run, another caller's do not.
        (await caller.Query<Customer>().ToListAsync(Ct)).Value.Select(c => c.Name).Should().Equal("Ann", "Cid");
        var other = () => Caller(scope, new Tenant(2)).Query<Customer>().ToListAsync(Ct);
        await other.Should().ThrowAsync<InvalidOperationException>().WithMessage("*one caller*");
        scope.ServiceProvider.GetRequiredService<CurrentTenant>().Id.Should().Be(1);
    }

    [Fact]
    public async Task Entering_without_a_required_value_throws_and_applies_nothing()
    {
        var provider = Build(useFactory: false);
        using var scope = provider.CreateScope();
        var caller = RequestCallers.Create<SalesContext>(
            scope.ServiceProvider,
            scope.ServiceProvider.GetRequiredService<ContextModel<SalesContext>>().Model,
            User,
            [],
            null);

        var enter = () => caller.EnterAsync(Ct);

        await enter.Should().ThrowAsync<InvalidOperationException>().WithMessage("*Required caller context*TenantContext*");
        scope.ServiceProvider.GetRequiredService<CurrentTenant>().Id.Should().BeNull();
    }

    [Fact]
    public async Task A_caller_with_its_own_scopes_cannot_enter_a_request()
    {
        var provider = Build(useFactory: false);
        var caller = provider.GetRequiredService<IApi<SalesContext>>().For(User).With(new Tenant(1));

        var enter = () => caller.EnterAsync(Ct);

        await enter.Should().ThrowAsync<InvalidOperationException>().WithMessage("*request scope*");
    }

    [Fact]
    public async Task Operations_share_the_request_context_and_leave_its_tracker_alone()
    {
        var provider = Build(useFactory: false);
        using var scope = provider.CreateScope();
        var caller = Caller(scope, new Tenant(1));

        (await caller.Query<Customer>().ToListAsync(Ct)).Value.Should().NotBeEmpty();

        // Request code that works on the shared context in between keeps its pending change.
        var context = scope.ServiceProvider.GetRequiredService<SalesContext>();
        var ann = await context.Customers.SingleAsync(c => c.Id == 1, Ct);
        ann.Name = "Anne";

        // The operation reads without tracking, so it sees the database, not the pending change.
        (await caller.Query<Customer>().ToListAsync(Ct)).Value.Select(c => c.Name).Should().Contain("Ann");

        Recorder.Events.Should().Equal("tracked 0", "tracked 1");
        context.Entry(ann).State.Should().Be(EntityState.Modified);
        await context.SaveChangesAsync(Ct);
        (await StoredCustomer(1)).Name.Should().Be("Anne");
    }

    [Fact]
    public async Task Insert_refuses_a_context_with_pending_changes()
    {
        var provider = Build(useFactory: false);
        using var scope = provider.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<SalesContext>();
        var ann = await context.Customers.SingleAsync(c => c.Id == 1, Ct);
        ann.Name = "Anne";

        var insert = () => Caller(scope, new Tenant(1)).InsertAsync(new Address { Id = 50, City = "Utrecht", TenantId = 1 }, Ct);

        // Its SaveChanges would write the pending change too, past every hook.
        await insert.Should().ThrowAsync<InvalidOperationException>().WithMessage("*pending changes*");
        context.Entry(ann).State.Should().Be(EntityState.Modified);
        (await StoredCustomer(1)).Name.Should().Be("Ann");
    }

    [Fact]
    public async Task Rejected_insert_detaches_only_what_it_added()
    {
        var provider = Build(useFactory: false);
        using var scope = provider.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<SalesContext>();
        var ann = await context.Customers.SingleAsync(c => c.Id == 1, Ct);
        var line = new OrderLine { Id = 50, OrderId = 1, ProductName = "Nail", Quantity = 0, TenantId = 1 };

        var result = await Caller(scope, new Tenant(1)).InsertAsync(line, Ct);

        result.IsSuccess.Should().BeFalse();
        context.Entry(ann).State.Should().Be(EntityState.Unchanged);
        context.Entry(line).State.Should().Be(EntityState.Detached);
    }

    [Fact]
    public async Task Failed_insert_restores_entities_its_hooks_changed()
    {
        var provider = Build(useFactory: false);
        using var scope = provider.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<SalesContext>();
        var ann = await context.Customers.SingleAsync(c => c.Id == 1, Ct);
        var line = new OrderLine { Id = 51, OrderId = 1, ProductName = "Nail", Quantity = 3, TenantId = 1 };

        // RenameAnnThenReject renames the tracked Ann, saves, then rejects: the transaction rolls back.
        var result = await Caller(scope, new Tenant(1)).InsertAsync(line, Ct);

        result.IsSuccess.Should().BeFalse();
        context.Entry(ann).State.Should().Be(EntityState.Unchanged);
        ann.Name.Should().Be("Ann");
        (await StoredCustomer(1)).Name.Should().Be("Ann");
    }

    [Fact]
    public async Task One_request_scope_serves_one_caller()
    {
        var provider = Build(useFactory: false);
        using var scope = provider.CreateScope();
        var caller = Caller(scope, new Tenant(1));
        await caller.Query<Customer>().ToListAsync(Ct);
        await caller.Query<Customer>().ToListAsync(Ct);

        // Caller context classes set scoped state; a second caller would inherit what the first one's classes set
        // and its own optional classes did not overwrite.
        var other = () => Caller(scope, new Tenant(2)).Query<Customer>().ToListAsync(Ct);
        var narrowed = () => caller.With(new Region("North")).Query<Customer>().ToListAsync(Ct);

        await other.Should().ThrowAsync<InvalidOperationException>().WithMessage("*one caller*");
        await narrowed.Should().ThrowAsync<InvalidOperationException>().WithMessage("*one caller*");
        scope.ServiceProvider.GetRequiredService<CurrentTenant>().Id.Should().Be(1);
    }

    [Fact]
    public async Task With_a_factory_each_operation_gets_its_own_context()
    {
        var provider = Build(useFactory: true);
        using var scope = provider.CreateScope();
        var caller = Caller(scope, new Tenant(1));

        await caller.Query<Customer>().ToListAsync(Ct);
        await caller.Query<Customer>().ToListAsync(Ct);

        var created = ((CountingFactory)provider.GetRequiredService<IDbContextFactory<SalesContext>>()).Created;
        created.Should().HaveCount(2);
        created[0].ContextId.Should().NotBe(created[1].ContextId);
    }

    [Fact]
    public async Task The_request_scope_is_not_disposed()
    {
        var provider = Build(useFactory: false);
        using var scope = provider.CreateScope();
        var tenant = scope.ServiceProvider.GetRequiredService<CurrentTenant>();

        await Caller(scope, new Tenant(1)).Query<Customer>().ToListAsync(Ct);

        scope.ServiceProvider.GetRequiredService<CurrentTenant>().Should().BeSameAs(tenant);
        scope.ServiceProvider.GetRequiredService<SalesContext>().Customers.Should().NotBeNull();
        var query = async () => await scope.ServiceProvider.GetRequiredService<SalesContext>().Customers.CountAsync(Ct);
        await query.Should().NotThrowAsync();
    }

    [Fact]
    public async Task In_process_callers_still_use_a_new_scope()
    {
        var provider = Build(useFactory: false);
        using var scope = provider.CreateScope();

        var api = provider.GetRequiredService<IApi<SalesContext>>();
        var result = await api.For(User).With(new Tenant(1)).Query<Customer>().ToListAsync(Ct);

        result.Value.Should().NotBeEmpty();
        scope.ServiceProvider.GetRequiredService<CurrentTenant>().Id.Should().BeNull();
    }

    public void Dispose()
    {
        _provider?.Dispose();
        Db.Dispose();
    }

    private static ApiCaller<SalesContext> Caller(IServiceScope scope, Tenant tenant)
        => RequestCallers.Create<SalesContext>(
            scope.ServiceProvider,
            scope.ServiceProvider.GetRequiredService<ContextModel<SalesContext>>().Model,
            User,
            [(typeof(Tenant), tenant)],
            null);

    private async Task<Customer> StoredCustomer(int id)
    {
        await using var context = Db.NewContext();
        return await context.Customers.AsNoTracking().SingleAsync(c => c.Id == id, Ct);
    }

    private ServiceProvider Build(bool useFactory)
    {
        var services = new ServiceCollection();
        if (useFactory)
        {
            services.AddDbContextFactory<SalesContext, CountingFactory>(o => Db.Database.Use(o));
        }
        else
        {
            services.AddDbContext<SalesContext>(o => Db.Database.Use(o));
        }

        services.AddScoped<CurrentTenant>();
        services.AddScoped<TenantFilter>();
        services.AddScoped<TenantContext>();
        services.AddScoped<TrackerFilter>();
        services.AddScoped<PositiveQuantity>();
        services.AddScoped<RenameAnnThenReject>();
        services.AddSingleton(Recorder);
        services.AddTestModel<SalesContext>(SalesModel.Build(
            customer: c => c.Filter<TrackerFilter>(),
            extra: b => b.CallerContext<Tenant, TenantContext>(),
            orderLine: l => l.Validate<PositiveQuantity>().AfterInsert<RenameAnnThenReject>()));
        services.AddInProcessApi<SalesContext>();
        _provider = services.BuildServiceProvider();
        return _provider;
    }

    private sealed class RenameAnnThenReject : IAfterInsert<OrderLine>
    {
        public async ValueTask<HookResult> AfterInsert(OrderLine item, WriteContext<OrderLine> context)
        {
            if (item.Id != 51)
            {
                return HookResult.Continue;
            }

            var ann = await context.DbContext.Set<Customer>().FindAsync([1], context.CancellationToken);
            ann!.Name = "Renamed";
            await context.DbContext.SaveChangesAsync(context.CancellationToken);
            return HookResult.Reject(ProblemKind.Invalid, "Rejected after saving.");
        }
    }

    private sealed class TrackerFilter(IServiceProvider services, HookRecorder recorder) : IFilter<Customer>
    {
        public Expression<Func<Customer, bool>> Filter(ReadContext context)
        {
            // Filters run before the operation's query, on the scope's own context.
            // With a factory the scope has no context of its own to look at.
            if (services.GetService<IDbContextFactory<SalesContext>>() is null)
            {
                recorder.Events.Add("tracked " + services.GetRequiredService<SalesContext>().ChangeTracker.Entries().Count());
            }

            return c => true;
        }
    }

    private sealed class CountingFactory(DbContextOptions<SalesContext> options) : IDbContextFactory<SalesContext>
    {
        public List<SalesContext> Created { get; } = [];

        public SalesContext CreateDbContext()
        {
            var context = new SalesContext(options);
            lock (Created)
            {
                Created.Add(context);
            }

            return context;
        }
    }
}
