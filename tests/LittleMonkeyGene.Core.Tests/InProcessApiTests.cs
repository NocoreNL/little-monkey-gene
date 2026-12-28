using System.Collections.Concurrent;
using System.Security.Claims;
using LittleMonkeyGene.Core.Tests.Sales;
using LittleMonkeyGene.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace LittleMonkeyGene.Core.Tests;

public sealed class InProcessApiTests : IDisposable
{
    private static readonly ClaimsPrincipal User = new(new ClaimsIdentity([new Claim("sub", "user")], "test"));

    private ServiceProvider? _provider;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private SalesDb Db { get; } = SalesDb.CreateSeeded();

    private HookRecorder Recorder { get; } = new();

    private ConcurrentQueue<int?> ContextTenants { get; } = new();

    private ServiceProvider Provider => _provider ?? Build(null, null, false);

    [Fact]
    public async Task Tenant_comes_from_with()
    {
        var result = await Api().For(User).With(new Tenant(1)).Query<Customer>().OrderBy(c => c.Name).ToListAsync(Ct);
        result.Value.Select(c => c.Name).Should().Equal("Ann", "Cid");
    }

    [Fact]
    public async Task Navigating_predicate_is_guarded_end_to_end()
        => (await Api().For(User).With(new Tenant(1)).Query<Order>().Where(o => o.Customer!.Name == "Bob").CountAsync(Ct))
            .Value.Should().Be(0);

    [Fact]
    public async Task Missing_required_value_throws_before_any_hook()
    {
        var call = () => Api(customer: c => c.Filter<RecordingCustomerFilter>()).For(User).Query<Customer>().ToListAsync(Ct);
        await call.Should().ThrowAsync<InvalidOperationException>().WithMessage("*TenantContext*");
        Recorder.Events.Should().BeEmpty();
    }

    [Fact]
    public async Task Context_for_the_user_satisfies_a_required_class()
    {
        var user = new ClaimsPrincipal(new ClaimsIdentity([new Claim("tenant", "1")], "test"));
        var api = Api(callerContexts: b => b
            .CallerContext<ClaimsPrincipal, TenantFromClaim>()
            .CallerContext<Tenant, TenantFromClaim>());

        var result = await api.For(user).Query<Customer>().OrderBy(c => c.Name).ToListAsync(Ct);

        result.Value.Select(c => c.Name).Should().Equal("Ann", "Cid");
    }

    [Fact]
    public async Task Optional_context_may_be_left_out()
    {
        var api = Api(callerContexts: b => b.CallerContext<Tenant, TenantContext>(optional: true));

        var result = await api.For(User).Query<Customer>().ToListAsync(Ct);

        result.IsSuccess.Should().BeTrue();
        result.Value.Should().BeEmpty(); // no tenant, so the tenant filter matches nothing
    }

    [Fact]
    public async Task Value_without_context_class_throws()
    {
        var call = () => Api().For(User).With(new Tenant(1)).With(42).Query<Customer>().ToListAsync(Ct);
        await call.Should().ThrowAsync<InvalidOperationException>().WithMessage("*Int32*");
    }

    [Fact]
    public void Same_value_type_twice_throws()
    {
        var call = () => Api().For(User).With(new Tenant(1)).With(new Tenant(2));
        call.Should().Throw<InvalidOperationException>().WithMessage("*Tenant*");
    }

    [Fact]
    public void User_cannot_be_passed_with_with()
    {
        var call = () => Api().For(User).With(User);
        call.Should().Throw<InvalidOperationException>().WithMessage("*For*");
    }

    [Fact]
    public async Task Failing_apply_throws()
    {
        var call = () => Api().For(User).With(new Tenant(0)).Query<Customer>().ToListAsync(Ct);
        await call.Should().ThrowAsync<InvalidOperationException>().WithMessage("*not positive*");
    }

    [Fact]
    public async Task Surrounding_scope_is_not_inherited()
    {
        var provider = Provider;
        await using var outer = provider.CreateAsyncScope();
        outer.ServiceProvider.GetRequiredService<CurrentTenant>().Id = 2;
        var api = outer.ServiceProvider.GetRequiredService<IApi<SalesContext>>();

        var result = await api.For(User).With(new Tenant(1)).Query<Customer>().OrderBy(c => c.Name).ToListAsync(Ct);

        result.Value.Select(c => c.Name).Should().Equal("Ann", "Cid");
        outer.ServiceProvider.GetRequiredService<CurrentTenant>().Id.Should().Be(2);
    }

    [Fact]
    public async Task Parallel_operations_do_not_share_state()
    {
        var api = Api();
        var reads = Enumerable.Range(0, 20).SelectMany(_ => new[] { Names(api, 1), Names(api, 2) }).ToArray();

        var results = await Task.WhenAll(reads);

        for (var i = 0; i < results.Length; i += 2)
        {
            results[i].Should().Equal("Ann", "Cid");
            results[i + 1].Should().Equal("Bob");
        }
    }

    [Fact]
    public async Task Denied_read_is_a_problem()
    {
        var result = await Api(customer: c => c.Authorize<DenyCustomers>()).For(User).With(new Tenant(1))
            .Query<Customer>().ToListAsync(Ct);

        result.IsSuccess.Should().BeFalse();
        result.Problem!.Kind.Should().Be(ProblemKind.Forbidden);
    }

    [Fact]
    public async Task Denied_type_inside_predicate_is_a_problem()
    {
        var result = await Api(customer: c => c.Authorize<DenyCustomers>()).For(User).With(new Tenant(1))
            .Query<Order>().Where(o => o.Customer!.Name == "x").ToListAsync(Ct);

        result.IsSuccess.Should().BeFalse();
        result.Problem!.Kind.Should().Be(ProblemKind.Forbidden);
        ((Func<IReadOnlyList<Order>>)(() => result.Value)).Should().Throw<InvalidOperationException>();
    }

    [Fact]
    public void Default_result_is_not_a_success()
    {
        var result = default(ApiResult<int>);
        result.IsSuccess.Should().BeFalse();
        ((Func<int>)(() => result.Value)).Should().Throw<InvalidOperationException>();
    }

    [Fact]
    public async Task Paging_is_stable_and_filtered_first()
    {
        var caller = Api().For(User).With(new Tenant(1));

        var orders = await caller.Query<Order>().Skip(1).Take(2).ToListAsync(Ct);
        var lines = await caller.Query<OrderLine>().Take(1).ToListAsync(Ct);

        orders.Value.Select(o => o.Id).Should().Equal(2, 3);
        lines.Value.Select(l => l.ProductName).Should().Equal("Hammer");
    }

    [Fact]
    public void Skips_adding_up_past_int_max_are_out_of_range()
    {
        var query = Api().For(User).With(new Tenant(1)).Query<Order>().Skip(int.MaxValue);

        var skip = () => query.Skip(1);

        skip.Should().Throw<ArgumentOutOfRangeException>().WithParameterName("count");
    }

    [Fact]
    public async Task Paging_follows_the_callers_order_then_the_key()
    {
        var caller = Api().For(User).With(new Tenant(1));

        var orders = await caller.Query<Order>().OrderByDescending(o => o.Status).Skip(1).Take(2).ToListAsync(Ct);
        var first = await caller.Query<Order>().OrderBy(o => o.Status).FirstOrDefaultAsync(Ct);

        orders.Value.Select(o => o.Id).Should().Equal(1, 2); // Closed 3, then Open 1, 2, 4 by key
        first.Value!.Id.Should().Be(1);
    }

    [Fact]
    public async Task Ordering_is_guarded()
    {
        var result = await Api().For(User).With(new Tenant(1)).Query<Order>()
            .OrderByDescending(o => o.Customer!.Name).ThenBy(o => o.Id).ToListAsync(Ct);

        // Visible customers descending (Cid 3, Ann 1), then O4 without a customer, then O2 whose customer is hidden.
        result.Value.Select(o => o.Id).Should().Equal(3, 1, 4, 2);
    }

    [Fact]
    public async Task Order_by_replaces_an_earlier_ordering()
    {
        var result = await Api().For(User).With(new Tenant(1)).Query<Customer>()
            .OrderBy(c => c.Name).OrderByDescending(c => c.Age).ToListAsync(Ct);

        result.Value.Select(c => c.Name).Should().Equal("Cid", "Ann");
    }

    [Fact]
    public async Task Count_and_any_are_filtered()
    {
        var customers = Api().For(User).With(new Tenant(2)).Query<Customer>();

        (await customers.CountAsync(Ct)).Value.Should().Be(1);
        (await customers.AnyAsync(Ct)).Value.Should().BeTrue();
        (await customers.Where(c => c.Name == "Ann").AnyAsync(Ct)).Value.Should().BeFalse();
    }

    [Fact]
    public async Task First_or_default_without_rows_is_success_with_null()
    {
        var result = await Api().For(User).With(new Tenant(1)).Query<Customer>().Where(c => c.Name == "Bob").FirstOrDefaultAsync(Ct);

        result.IsSuccess.Should().BeTrue();
        result.Value.Should().BeNull();
    }

    [Fact]
    public async Task Results_are_not_tracked()
    {
        var customers = Api().For(User).With(new Tenant(1)).Query<Customer>().OrderBy(c => c.Name);
        var first = await customers.ToListAsync(Ct);

        first.Value[0].Name = "Changed";
        var second = await customers.ToListAsync(Ct);

        second.Value.Select(c => c.Name).Should().Equal("Ann", "Cid");
    }

    [Fact]
    public async Task Operation_context_tracks_nothing()
    {
        var api = Api(useFactory: true);

        var result = await api.For(User).With(new Tenant(1)).Query<Customer>().ToListAsync(Ct);

        result.Value.Should().HaveCount(2);
        var factory = (RecordingFactory)Provider.GetRequiredService<IDbContextFactory<SalesContext>>();
        factory.Created.Should().ContainSingle().Which.TrackedAtDispose.Should().Be(0);
    }

    [Fact]
    public async Task Database_context_is_created_after_caller_contexts_ran()
    {
        var result = await Api().For(User).With(new Tenant(1)).Query<Customer>().ToListAsync(Ct);

        result.IsSuccess.Should().BeTrue();
        ContextTenants.Should().Equal(1);
    }

    [Fact]
    public async Task Caller_contexts_run_user_first_then_chain_order_then_by_full_name()
    {
        var api = Api(callerContexts: b => b
            .CallerContext<Tenant, TenantRecorderB>()
            .CallerContext<Region, RegionRecorder>()
            .CallerContext<Tenant, TenantRecorderA>()
            .CallerContext<ClaimsPrincipal, UserRecorder>());

        (await api.For(User).With(new Tenant(1)).With(new Region("north")).Query<Order>().CountAsync(Ct)).IsSuccess.Should().BeTrue();
        (await api.For(User).With(new Region("south")).With(new Tenant(2)).Query<Order>().CountAsync(Ct)).IsSuccess.Should().BeTrue();

        string[] expected = ["user", "tenant A 1", "tenant B 1", "region north", "user", "region south", "tenant A 2", "tenant B 2"];
        Recorder.Events.Should().Equal(expected);
    }

    [Fact]
    public async Task Unregistered_entity_type_is_not_found()
    {
        var result = await Api().For(User).With(new Tenant(1)).Query<CustomerNote>().ToListAsync(Ct);

        result.IsSuccess.Should().BeFalse();
        result.Problem!.Kind.Should().Be(ProblemKind.NotFound);
        ContextTenants.Should().Equal(1); // the problem comes from the operation, after the caller contexts ran
    }

    [Fact]
    public async Task Context_factory_is_used_when_registered()
    {
        var api = Api(useFactory: true);

        var result = await api.For(User).With(new Tenant(1)).Query<Customer>().OrderBy(c => c.Name).ToListAsync(Ct);

        result.Value.Select(c => c.Name).Should().Equal("Ann", "Cid");
        var factory = (RecordingFactory)Provider.GetRequiredService<IDbContextFactory<SalesContext>>();
        factory.Created.Should().ContainSingle().Which.IsDisposed.Should().BeTrue();
    }

    [Fact]
    public async Task Captured_query_of_another_context_throws()
    {
        await using var other = Db.NewContext();
        IEnumerable<int?> ids = other.Customers.Select(c => (int?)c.Id);
        var call = () => Api().For(User).With(new Tenant(1)).Query<Order>().Where(o => ids.Contains(o.CustomerId)).ToListAsync(Ct);
        await call.Should().ThrowAsync<InvalidOperationException>().WithMessage("*multiple context instances*");
    }

    [Fact]
    public async Task Unsupported_lambda_throws_before_any_hook()
    {
        var call = () => Api(customer: c => c.Filter<RecordingCustomerFilter>()).For(User).With(new Tenant(1))
            .Query<Customer>().Where(c => c.Name.GetHashCode() == 1).ToListAsync(Ct);
        await call.Should().ThrowAsync<NotSupportedException>().WithMessage("*GetHashCode*");
        Recorder.Events.Should().BeEmpty();
    }

    [Fact]
    public async Task Entity_or_sequence_key_throws_before_any_hook()
    {
        var customers = Api(customer: c => c.Filter<RecordingCustomerFilter>()).For(User).With(new Tenant(1)).Query<Customer>();

        var byEntity = () => customers.OrderBy(c => c.Address).ToListAsync(Ct);
        var bySequence = () => customers.OrderBy(c => c.Orders.Select(o => o.Id)).ToListAsync(Ct);

        await byEntity.Should().ThrowAsync<NotSupportedException>().WithMessage("'c.Address' is not supported*a single value*");
        await bySequence.Should().ThrowAsync<NotSupportedException>().WithMessage("*a single value*");
        Recorder.Events.Should().BeEmpty();
    }

    [Fact]
    public void Then_by_without_order_throws()
    {
        var call = () => Api().For(User).Query<Order>().ThenBy(o => o.Id);
        call.Should().Throw<InvalidOperationException>().WithMessage("*OrderBy*");
    }

    [Fact]
    public void Sort_then_without_order_is_refused()
    {
        var call = () => Api().For(User).Query<Order>().Sort(o => o.Id, descending: false, then: true);
        call.Should().Throw<InvalidOperationException>().WithMessage("*OrderBy*");
    }

    [Fact]
    public void Filtering_or_ordering_after_paging_throws()
    {
        var paged = Api().For(User).Query<Order>().Take(2);

        ((Action)(() => paged.Where(o => o.Id > 1))).Should().Throw<InvalidOperationException>().WithMessage("*before Skip and Take*");
        ((Action)(() => paged.OrderBy(o => o.Id))).Should().Throw<InvalidOperationException>().WithMessage("*before Skip and Take*");
    }

    [Fact]
    public async Task Skip_after_take_shortens_the_page()
    {
        var result = await Api().For(User).With(new Tenant(1)).Query<Order>().Take(3).Skip(1).ToListAsync(Ct);
        result.Value.Select(o => o.Id).Should().Equal(2, 3);
    }

    [Fact]
    public void Query_description_is_immutable()
    {
        var query = Api().For(User).Query<Order>();

        query.Where(o => o.Id == 1).Should().NotBeSameAs(query);
        query.OrderBy(o => o.Id).Should().NotBeSameAs(query);
        query.Take(1).Should().NotBeSameAs(query);
    }

    public void Dispose()
    {
        _provider?.Dispose();
        Db.Dispose();
    }

    private static async Task<string[]> Names(IApi<SalesContext> api, int tenant)
    {
        var result = await api.For(User).With(new Tenant(tenant)).Query<Customer>().OrderBy(c => c.Name).ToListAsync(Ct);
        return [.. result.Value.Select(c => c.Name)];
    }

    /// <summary>
    /// Gets the API of this test's provider, building the provider on the first call. Configuration can only be
    /// given to the first call; a later call with configuration throws rather than ignoring it.
    /// </summary>
    private IApi<SalesContext> Api(
        Action<EntityBuilder<Customer>>? customer = null,
        Action<ApiModelBuilder>? callerContexts = null,
        bool useFactory = false)
    {
        if (_provider is null)
        {
            Build(customer, callerContexts, useFactory);
        }
        else if (customer is not null || callerContexts is not null || useFactory)
        {
            throw new InvalidOperationException("The provider of this test is already built; configure it in the first Api call.");
        }

        return Provider.GetRequiredService<IApi<SalesContext>>();
    }

    private ServiceProvider Build(
        Action<EntityBuilder<Customer>>? customer,
        Action<ApiModelBuilder>? callerContexts,
        bool useFactory)
    {
        var services = new ServiceCollection();
        if (useFactory)
        {
            services.AddDbContextFactory<SalesContext, RecordingFactory>(o => Db.Database.Use(o));
        }
        else
        {
            // The options are scoped, so this runs when an operation creates its context: it records the tenant the
            // context would see, as a context reading tenant state in its constructor or OnConfiguring would.
            services.AddDbContext<SalesContext>((sp, o) =>
            {
                ContextTenants.Enqueue(sp.GetRequiredService<CurrentTenant>().Id);
                Db.Database.Use(o);
            });
        }

        services.AddScoped<CurrentTenant>();
        services.AddScoped<TenantFilter>();
        services.AddScoped<DenyCustomers>();
        services.AddScoped<RecordingCustomerFilter>();
        services.AddScoped<TenantContext>();
        services.AddScoped<TenantFromClaim>();
        services.AddScoped<UserRecorder>();
        services.AddScoped<RegionRecorder>();
        services.AddScoped<TenantRecorderA>();
        services.AddScoped<TenantRecorderB>();
        services.AddSingleton(Recorder);
        services.AddTestModel<SalesContext>(SalesModel.Build(
            customer: customer,
            extra: callerContexts ?? (b => b.CallerContext<Tenant, TenantContext>())));
        services.AddInProcessApi<SalesContext>();
        _provider = services.BuildServiceProvider();
        return _provider;
    }

    private sealed class RecordingFactory(DbContextOptions<SalesContext> options) : IDbContextFactory<SalesContext>
    {
        public List<RecordingContext> Created { get; } = [];

        public SalesContext CreateDbContext()
        {
            var context = new RecordingContext(options);
            lock (Created)
            {
                Created.Add(context);
            }

            return context;
        }
    }

    private sealed class RecordingContext(DbContextOptions<SalesContext> options) : SalesContext(options)
    {
        public bool IsDisposed { get; private set; }

        /// <summary>
        /// Gets the number of entities the change tracker held when the operation disposed the context.
        /// </summary>
        public int TrackedAtDispose { get; private set; } = -1;

        public override void Dispose()
        {
            Record();
            base.Dispose();
        }

        public override ValueTask DisposeAsync()
        {
            Record();
            return base.DisposeAsync();
        }

        private void Record()
        {
            if (!IsDisposed)
            {
                TrackedAtDispose = ChangeTracker.Entries().Count();
                IsDisposed = true;
            }
        }
    }
}
