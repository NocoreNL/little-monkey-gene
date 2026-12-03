using System.Security.Claims;
using LittleMonkeyGene.Core.Tests.Shop;
using Microsoft.Extensions.DependencyInjection;

namespace LittleMonkeyGene.Core.Tests;

public class ReadPipelineTests
{
    private static readonly ReadRequest Products = new("Products");
    private static readonly ReadRequest ProductsViaCategory = new("Categories", "Products");

    [Fact]
    public async Task No_hooks_returns_everything()
        => Assert.Equal(["Drill", "Hammer", "Saw"], await Names(Shop(), Products));

    [Fact]
    public async Task Base_type_filter_applies_to_entity()
        => Assert.Equal(["Hammer", "Saw"], await Names(Tenanted(), Products));

    [Fact]
    public async Task Base_type_filter_uses_current_tenant()
        => Assert.Equal(["Drill"], await Names(Tenanted(), Products, tenant: 2));

    [Fact]
    public async Task Filters_are_anded()
        => Assert.Equal(["Hammer"], await Names(TenantedAndActive(), Products));

    [Fact]
    public async Task Scoped_filter_is_skipped_elsewhere()
        => Assert.Equal(["Hammer", "Saw"], await Names(TenantedAndActive(), ProductsViaCategory));

    [Fact]
    public async Task Unscoped_filter_applies_via_navigation()
        => Assert.Equal(["Hammer", "Saw"], await Names(Tenanted(), ProductsViaCategory));

    [Fact]
    public async Task Exclusion_scope_applies_at_root_only()
    {
        var model = Shop(p => p.ScopedFilter<ActiveExceptViaCategory>());
        Assert.Equal(["Drill", "Hammer"], await Names(model, Products));
        Assert.Equal(["Drill", "Hammer", "Saw"], await Names(model, ProductsViaCategory));
    }

    [Fact]
    public async Task Async_filter_is_awaited()
        => Assert.Equal(["Hammer", "Saw"], await Names(Shop(p => p.AsyncFilter<CheapAsyncFilter>()), Products));

    [Fact]
    public async Task Explicit_scope_is_honoured()
    {
        var model = Shop(p => p.ScopedFilter<ExplicitScopeFilter>());
        Assert.Equal(["Saw"], await Names(model, Products));
        Assert.Equal(["Drill", "Hammer", "Saw"], await Names(model, ProductsViaCategory));
    }

    [Fact]
    public async Task Reference_navigation_reads_parent()
        => Assert.Equal(["Tools", "Tools", "Tools"], await Names(Shop(), new ReadRequest("Products", "Category")));

    [Fact]
    public async Task Filter_sees_its_path()
    {
        var recorder = new Recorder();
        await Read(Shop(p => p.Filter<PathRecordingFilter>()), ProductsViaCategory, recorder: recorder);
        var path = Assert.Single(recorder.Paths);
        Assert.Equal([new NavigationHop(typeof(Category), "Products")], path);
    }

    [Fact]
    public async Task Unknown_set_is_not_found()
    {
        var result = await Read(Shop(), new ReadRequest("Nope"));
        Assert.Equal(ProblemKind.NotFound, result.Problem!.Kind);
        Assert.Empty(result.Items);
    }

    [Fact]
    public async Task Unknown_navigation_is_not_found()
        => Assert.Equal(
            ProblemKind.NotFound,
            (await Read(Shop(), new ReadRequest("Categories", "Nope"))).Problem!.Kind);

    [Fact]
    public async Task Denied_read_on_navigation_target_rejects_whole_request()
    {
        var result = await Read(Shop(p => p.Authorize<DenyProducts>()), ProductsViaCategory);
        Assert.Equal(ProblemKind.Forbidden, result.Problem!.Kind);
        Assert.Empty(result.Items);
    }

    [Fact]
    public void Base_filter_on_unrelated_type_throws_at_build()
        => Assert.Throws<InvalidOperationException>(() =>
            new ApiModelBuilder()
                .Entity<Category>("Categories", c => c.BaseFilter<ITenantOwned, TenantFilter>())
                .Build());

    [Fact]
    public async Task Filter_out_of_scope_is_never_resolved()
    {
        var result = await Read(
            Shop(p => p.ScopedFilter<ActiveOnlyFilter>()),
            ProductsViaCategory,
            registerHooks: false);
        Assert.Null(result.Problem);
        Assert.Equal(3, result.Items.Count);
    }

    [Fact]
    public async Task A_read_is_a_single_query()
    {
        var commands = new List<string>();
        await Read(TenantedAndActive(), ProductsViaCategory, log: commands.Add);
        Assert.Single(commands);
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
        Assert.Null(result.Problem);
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
