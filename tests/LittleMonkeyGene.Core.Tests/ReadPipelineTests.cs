using System.Security.Claims;
using LittleMonkeyGene.Core.Tests.Shop;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace LittleMonkeyGene.Core.Tests;

public class ReadPipelineTests
{
    private static readonly ReadRequest Products = new("Products");
    private static readonly ReadRequest ProductsViaCategory = new("Categories", "Products");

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
        => (await Names(Shop(), new ReadRequest("Products", "Category"))).Should().Equal(["Tools", "Tools", "Tools"]);

    [Fact]
    public async Task Filter_sees_its_path()
    {
        var recorder = new Recorder();
        await Read(Shop(p => p.Filter<PathRecordingFilter>()), ProductsViaCategory, recorder: recorder);
        var path = recorder.Paths.Should().ContainSingle().Subject;
        path.Should().Equal([new NavigationHop(typeof(Category), "Products")]);
    }

    [Fact]
    public async Task Unknown_set_is_not_found()
    {
        var result = await Read(Shop(), new ReadRequest("Nope"));
        result.Problem!.Kind.Should().Be(ProblemKind.NotFound);
        result.Items.Should().BeEmpty();
    }

    [Fact]
    public async Task Unknown_navigation_is_not_found()
    {
        var result = await Read(Shop(), new ReadRequest("Categories", "Nope"));

        result.Problem!.Kind.Should().Be(ProblemKind.NotFound);
    }

    [Fact]
    public async Task Denied_read_on_navigation_target_rejects_whole_request()
    {
        var result = await Read(Shop(p => p.Authorize<DenyProducts>()), ProductsViaCategory);
        result.Problem!.Kind.Should().Be(ProblemKind.Forbidden);
        result.Items.Should().BeEmpty();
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
        result.Items.Should().HaveCount(3);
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
        var result = await ReadSales(new ReadRequest("Orders", "Customer"));

        result.Problem.Should().BeNull();
        result.Items.Should().NotContainNulls();
        result.Items.Cast<Sales.Customer>().Select(c => c.Name).Order().Should().Equal("Ann", "Bob", "Cid");
    }

    [Fact]
    public async Task Read_does_not_track_or_fix_up_to_entities_the_context_already_tracks()
    {
        var services = new ServiceCollection();
        services.AddScoped(_ => new Sales.CurrentTenant { Id = 1 });
        services.AddScoped<Sales.TenantFilter>();
        await using var provider = services.BuildServiceProvider();
        await using var scope = provider.CreateAsyncScope();
        using var db = Sales.SalesDb.CreateSeeded();
        await using var context = db.NewContext();

        // Bob belongs to tenant 2. The context tracks him from earlier work, so a tracking read of order 2 would
        // fix its Customer up to him although this operation's filters hide him.
        var bob = await context.Customers.SingleAsync(c => c.Id == 2, TestContext.Current.CancellationToken);
        var operation = new OperationScope(scope.ServiceProvider, context, new ClaimsPrincipal());

        var result = await new ApiPipeline(Sales.SalesModel.Build()).ReadAsync(
            new ReadRequest("Orders"),
            operation,
            TestContext.Current.CancellationToken);

        result.Problem.Should().BeNull();
        result.Items.Cast<Sales.Order>().Should().OnlyContain(o => o.Customer == null);
        context.ChangeTracker.Entries().Should().ContainSingle().Which.Entity.Should().BeSameAs(bob);
    }

    private static async Task<ReadResult> ReadSales(ReadRequest request)
    {
        var model = new ApiModelBuilder()
            .Entity<Sales.Order>("Orders", _ => { })
            .Entity<Sales.Customer>("Customers", _ => { })
            .Reference<Sales.Order, Sales.Customer>("Customer", o => o.Customer!)
            .Build();
        await using var provider = new ServiceCollection().BuildServiceProvider();
        await using var scope = provider.CreateAsyncScope();
        using var db = Sales.SalesDb.CreateSeeded();
        await using var context = db.NewContext();
        var operation = new OperationScope(scope.ServiceProvider, context, new ClaimsPrincipal());
        return await new ApiPipeline(model).ReadAsync(request, operation, TestContext.Current.CancellationToken);
    }

    private static ApiModel Tenanted()
        => Shop(p => p.BaseFilter<ITenantOwned, TenantFilter>());

    private static ApiModel TenantedAndActive()
        => Shop(p => p.BaseFilter<ITenantOwned, TenantFilter>().ScopedFilter<ActiveOnlyFilter>());

    private static ApiModel Shop(Action<EntityBuilder<Product>>? product = null)
        => new ApiModelBuilder()
            .Entity<Category>("Categories", _ => { })
            .Entity<Product>("Products", product ?? (_ => { }))
            .Collection<Category, Product>("Products", c => c.Products)
            .Reference<Product, Category>("Category", p => p.Category)
            .Build();

    private static async Task<string[]> Names(ApiModel model, ReadRequest request, int tenant = 1)
    {
        var result = await Read(model, request, tenant);
        result.Problem.Should().BeNull();
        return [.. result.Items.Select(i => i is Product p ? p.Name : ((Category)i).Name).Order()];
    }

    private static async Task<ReadResult> Read(
        ApiModel model,
        ReadRequest request,
        int tenant = 1,
        bool registerHooks = true,
        Recorder? recorder = null,
        Action<string>? log = null)
    {
        var services = new ServiceCollection();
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
        }

        await using var provider = services.BuildServiceProvider();
        await using var scope = provider.CreateAsyncScope();
        using var db = ShopDb.CreateSeeded(log);
        await using var context = db.NewContext();
        var operation = new OperationScope(scope.ServiceProvider, context, new ClaimsPrincipal());
        return await new ApiPipeline(model).ReadAsync(request, operation, TestContext.Current.CancellationToken);
    }
}
