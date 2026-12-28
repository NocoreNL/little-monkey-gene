using System.Security.Claims;
using LittleMonkeyGene.Core.Tests.Shop;
using LittleMonkeyGene.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace LittleMonkeyGene.Core.Tests;

public class ReadFilterTests
{
    private static readonly Func<ApiCaller<ShopContext>, ApiQuery<Product>> Products = caller => caller.Query<Product>();

    private static readonly Func<ApiCaller<ShopContext>, ApiQuery<Product>> ProductsViaCategory
        = caller => caller.Query<Category>().SelectMany(c => c.Products);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task No_hooks_returns_everything()
        => (await Names(Shop(), Products)).Should().Equal(["Drill", "Hammer", "Saw"]);

    [Fact]
    public async Task Base_type_filter_applies_to_entity()
        => (await Names(Tenanted(), Products)).Should().Equal(["Hammer", "Saw"]);

    [Fact]
    public async Task Base_type_filter_uses_current_tenant()
        => (await Names(Tenanted(), Products, tenant: 2)).Should().Equal(["Drill"]);

    [Fact]
    public async Task Filters_are_anded()
        => (await Names(TenantedAndActive(), Products)).Should().Equal(["Hammer"]);

    [Fact]
    public async Task Scoped_filter_is_skipped_elsewhere()
        => (await Names(TenantedAndActive(), ProductsViaCategory)).Should().Equal(["Hammer", "Saw"]);

    [Fact]
    public async Task Unscoped_filter_applies_via_navigation()
        => (await Names(Tenanted(), ProductsViaCategory)).Should().Equal(["Hammer", "Saw"]);

    [Fact]
    public async Task Exclusion_scope_applies_at_root_only()
    {
        var model = Shop(p => p.ScopedFilter<ActiveExceptViaCategory>());
        (await Names(model, Products)).Should().Equal(["Drill", "Hammer"]);
        (await Names(model, ProductsViaCategory)).Should().Equal(["Drill", "Hammer", "Saw"]);
    }

    [Fact]
    public async Task Base_scoped_filter_applies_only_at_its_places()
    {
        var viaCategory = Shop(p => p.ScopedBaseFilter<ITenantOwned, TenantViaCategoryFilter>());
        (await Names(viaCategory, Products)).Should().Equal(["Drill", "Hammer", "Saw"]);
        (await Names(viaCategory, ProductsViaCategory)).Should().Equal(["Hammer", "Saw"]);

        var atRoot = Shop(p => p.ScopedBaseAsyncFilter<ITenantOwned, TenantAtRootAsyncFilter>());
        (await Names(atRoot, Products)).Should().Equal(["Hammer", "Saw"]);
        (await Names(atRoot, ProductsViaCategory)).Should().Equal(["Drill", "Hammer", "Saw"]);
    }

    [Fact]
    public async Task Async_filter_is_awaited()
        => (await Names(Shop(p => p.AsyncFilter<CheapAsyncFilter>()), Products)).Should().Equal(["Hammer", "Saw"]);

    [Fact]
    public async Task Explicit_scope_is_honoured()
    {
        var model = Shop(p => p.ScopedFilter<ExplicitScopeFilter>());
        (await Names(model, Products)).Should().Equal(["Saw"]);
        (await Names(model, ProductsViaCategory)).Should().Equal(["Drill", "Hammer", "Saw"]);
    }

    [Fact]
    public async Task Reference_navigation_reads_parent()
        => (await Names(Shop(), caller => caller.Query<Product>().Select(p => p.Category))).Should().Equal(["Tools", "Tools", "Tools"]);

    [Fact]
    public async Task Filter_sees_its_path()
    {
        var recorder = new Recorder();
        await Read(Shop(p => p.Filter<PathRecordingFilter>()), ProductsViaCategory, recorder: recorder);
        var path = recorder.Paths.Should().ContainSingle().Subject;
        path.Should().Equal([new NavigationHop(typeof(Category), "Products")]);
    }

    [Fact]
    public async Task Denied_read_on_navigation_target_rejects_whole_request()
    {
        var result = await Read(Shop(p => p.Authorize<DenyProducts>()), ProductsViaCategory);
        result.IsSuccess.Should().BeFalse();
        result.Problem!.Kind.Should().Be(ProblemKind.Forbidden);
    }

    [Fact]
    public void Base_filter_on_unrelated_type_throws_at_build()
    {
        var build = () => new ApiModelBuilder()
            .Entity<Category>("Categories", c => c.BaseFilter<ITenantOwned, TenantFilter>())
            .Build();

        build.Should().Throw<InvalidOperationException>();
    }

    [Fact]
    public async Task Filter_out_of_scope_is_never_resolved()
    {
        var result = await Read(
            Shop(p => p.ScopedFilter<ActiveOnlyFilter>()),
            ProductsViaCategory,
            registerHooks: false);
        result.Problem.Should().BeNull();
        result.Value.Should().HaveCount(3);
    }

    [Fact]
    public async Task A_read_is_a_single_query()
    {
        var commands = new List<string>();
        await Read(TenantedAndActive(), ProductsViaCategory, log: commands.Add);
        commands.Should().ContainSingle();
    }

    [Fact]
    public async Task Reference_navigation_never_yields_null()
    {
        // Order 4 has no customer; without filters nothing else would drop the missing reference.
        var model = ApiModelBuilder.For<Sales.SalesContext>()
            .Entity<Sales.Order>("Orders", _ => { })
            .Entity<Sales.Customer>("Customers", _ => { })
            .Reference<Sales.Order, Sales.Customer>("Customer", o => o.Customer!)
            .Build();
        using var db = Sales.SalesDb.CreateSeeded();
        var services = new ServiceCollection();
        services.AddDbContext<Sales.SalesContext>(o => db.Database.Use(o));
        services.AddTestModel<Sales.SalesContext>(model);
        services.AddInProcessApi<Sales.SalesContext>();
        await using var provider = services.BuildServiceProvider();

        var result = await provider.GetRequiredService<IApi<Sales.SalesContext>>().For(new ClaimsPrincipal())
            .Query<Sales.Order>().Select(o => o.Customer).ToListAsync(Ct);

        result.Problem.Should().BeNull();
        result.Value.Should().NotContainNulls();
        result.Value.Select(c => c.Name).Order().Should().Equal("Ann", "Bob", "Cid");
    }

    [Fact]
    public async Task Read_does_not_track_or_fix_up_to_entities_the_context_already_tracks()
    {
        using var db = Sales.SalesDb.CreateSeeded();
        var model = Sales.SalesModel.Build();
        var services = new ServiceCollection();
        services.AddDbContext<Sales.SalesContext>(o => db.Database.Use(o));
        services.AddScoped(_ => new Sales.CurrentTenant { Id = 1 });
        services.AddScoped<Sales.TenantFilter>();
        await using var provider = services.BuildServiceProvider();
        await using var scope = provider.CreateAsyncScope();

        // Bob belongs to tenant 2. The request's context tracks him from earlier work, so a tracking read of order 2
        // would fix its Customer up to him although this operation's filters hide him. A caller created for the
        // request runs in its scope, so the read sees that context.
        var context = scope.ServiceProvider.GetRequiredService<Sales.SalesContext>();
        var bob = await context.Customers.SingleAsync(c => c.Id == 2, Ct);
        var caller = RequestCallers.Create<Sales.SalesContext>(scope.ServiceProvider, model, new ClaimsPrincipal(), [], null);

        var result = await caller.Query<Sales.Order>().ToListAsync(Ct);

        result.Problem.Should().BeNull();
        result.Value.Should().OnlyContain(o => o.Customer == null);
        context.ChangeTracker.Entries().Should().ContainSingle().Which.Entity.Should().BeSameAs(bob);
    }

    private static ApiModel Tenanted()
        => Shop(p => p.BaseFilter<ITenantOwned, TenantFilter>());

    private static ApiModel TenantedAndActive()
        => Shop(p => p.BaseFilter<ITenantOwned, TenantFilter>().ScopedFilter<ActiveOnlyFilter>());

    private static ApiModel Shop(Action<EntityBuilder<Product>>? product = null)
        => ApiModelBuilder.For<ShopContext>()
            .Entity<Category>("Categories", _ => { })
            .Entity<Product>("Products", product ?? (_ => { }))
            .Collection<Category, Product>("Products", c => c.Products)
            .Reference<Product, Category>("Category", p => p.Category)
            .Build();

    private static async Task<string[]> Names<T>(ApiModel model, Func<ApiCaller<ShopContext>, ApiQuery<T>> query, int tenant = 1)
        where T : class
    {
        var result = await Read(model, query, tenant);
        result.Problem.Should().BeNull();
        return [.. result.Value.Select(i => i is Product p ? p.Name : ((Category)(object)i).Name).Order()];
    }

    private static async Task<ApiResult<IReadOnlyList<T>>> Read<T>(
        ApiModel model,
        Func<ApiCaller<ShopContext>, ApiQuery<T>> query,
        int tenant = 1,
        bool registerHooks = true,
        Recorder? recorder = null,
        Action<string>? log = null)
        where T : class
    {
        using var db = ShopDb.CreateSeeded(log);
        var services = new ServiceCollection();
        services.AddScoped(_ => db.NewContext());
        services.AddSingleton<ICurrentTenant>(new FixedTenant(tenant));
        services.AddSingleton(recorder ?? new Recorder());
        if (registerHooks)
        {
            services.AddScoped<TenantFilter>();
            services.AddScoped<ActiveOnlyFilter>();
            services.AddScoped<ActiveExceptViaCategory>();
            services.AddScoped<CheapAsyncFilter>();
            services.AddScoped<ExplicitScopeFilter>();
            services.AddScoped<PathRecordingFilter>();
            services.AddScoped<DenyProducts>();
            services.AddScoped<TenantViaCategoryFilter>();
            services.AddScoped<TenantAtRootAsyncFilter>();
        }

        services.AddTestModel<ShopContext>(model);
        services.AddInProcessApi<ShopContext>();
        await using var provider = services.BuildServiceProvider();
        return await query(provider.GetRequiredService<IApi<ShopContext>>().For(new ClaimsPrincipal())).ToListAsync(Ct);
    }
}
