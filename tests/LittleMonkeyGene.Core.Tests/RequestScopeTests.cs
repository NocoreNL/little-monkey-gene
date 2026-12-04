using System.Linq.Expressions;
using System.Security.Claims;
using LittleMonkeyGene.Core.Tests.Sales;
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
    public async Task Operations_share_the_request_context_and_start_with_an_empty_tracker()
    {
        var provider = Build(useFactory: false);
        using var scope = provider.CreateScope();
        var caller = Caller(scope, new Tenant(1));

        (await caller.Query<Customer>().ToListAsync(Ct)).Value.Should().NotBeEmpty();

        // Request code that touched the shared context in between leaves entities behind.
        var context = scope.ServiceProvider.GetRequiredService<SalesContext>();
        context.Attach(new Customer { Id = 1, Name = "Ann", TenantId = 1 });
        context.ChangeTracker.Entries().Should().NotBeEmpty();

        await caller.Query<Customer>().ToListAsync(Ct);

        Recorder.Events.Should().Equal("tracked 0", "tracked 0");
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
            scope.ServiceProvider.GetRequiredService<ApiModel>(),
            User,
            [(typeof(Tenant), tenant)]);

    private ServiceProvider Build(bool useFactory)
    {
        var services = new ServiceCollection();
        if (useFactory)
        {
            services.AddDbContextFactory<SalesContext, CountingFactory>(o => o.UseSqlite(Db.ConnectionString));
        }
        else
        {
            services.AddDbContext<SalesContext>(o => o.UseSqlite(Db.ConnectionString));
        }

        services.AddScoped<CurrentTenant>();
        services.AddScoped<TenantFilter>();
        services.AddScoped<TenantContext>();
        services.AddScoped<TrackerFilter>();
        services.AddSingleton(Recorder);
        services.AddSingleton(SalesModel.Build(
            customer: c => c.Filter<TrackerFilter>(),
            extra: b => b.CallerContext<Tenant, TenantContext>()));
        services.AddInProcessApi<SalesContext>();
        _provider = services.BuildServiceProvider();
        return _provider;
    }

    private sealed class TrackerFilter(IServiceProvider services, HookRecorder recorder) : IFilter<Customer>
    {
        public Expression<Func<Customer, bool>> Filter(ReadContext context)
        {
            // Filters run after the operation cleared the tracker and before its query, on the scope's own context.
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
