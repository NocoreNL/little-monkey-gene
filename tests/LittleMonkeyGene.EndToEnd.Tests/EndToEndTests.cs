using System.Security.Claims;
using LittleMonkeyGene.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace LittleMonkeyGene.EndToEnd.Tests;

/// <summary>
/// Uses the generator the way an application does: no hook is registered by hand.
/// </summary>
public sealed class EndToEndTests : IAsyncLifetime
{
    private TestDatabase _db = null!;
    private ServiceProvider _provider = null!;

    public async ValueTask InitializeAsync()
    {
        _db = await TestDatabase.CreateAsync();
        var services = new ServiceCollection();
        services.AddDbContext<ShopContext>(options => _db.Use(options, sharedConnection: true));
        services.AddScoped<CurrentTenant>();
        services.AddShopContextApi();
        _provider = services.BuildServiceProvider();

        await using var scope = _provider.CreateAsyncScope();
        var context = scope.ServiceProvider.GetRequiredService<ShopContext>();
        await context.Database.EnsureCreatedAsync();
        var tools = new Category { Name = "Tools" };
        tools.Products.Add(new Product { Name = "Hammer", TenantId = 1, Price = 10 });
        tools.Products.Add(new Product { Name = "Saw", TenantId = 1, Price = 20, Discontinued = true });
        tools.Products.Add(new Product { Name = "Drill", TenantId = 2, Price = 30 });
        context.Categories.Add(tools);
        await context.SaveChangesAsync();
    }

    public async ValueTask DisposeAsync()
    {
        await (_provider?.DisposeAsync() ?? ValueTask.CompletedTask);
        await (_db?.DisposeAsync() ?? ValueTask.CompletedTask);
    }

    [Fact]
    public void Generated_model_passes_startup_validation()
        => _provider.ValidateShopContextApi();

    [Fact]
    public async Task Root_read_applies_tenant_and_active()
        => (await Names(caller => caller.Query<Product>())).Should().Equal(["Hammer"]);

    [Fact]
    public async Task Navigation_read_applies_tenant_only()
        => (await Names(caller => caller.Query<Category>().SelectMany(c => c.Products))).Should().Equal(["Hammer", "Saw"]);

    [Fact]
    public async Task Reference_navigation_is_generated()
        => (await Names(caller => caller.Query<Product>().Select(p => p.Category))).Should().Equal(["Tools"]);

    [Fact]
    public async Task Insert_runs_generated_hooks()
    {
        var result = await Insert(new Product { Name = "  Nail ", Price = 1, TenantId = 1, CategoryId = 1 });
        result.Problem.Should().BeNull();
        (await Names(caller => caller.Query<Product>())).Should().Contain("Nail");
    }

    [Fact]
    public async Task Insert_is_rejected_by_validator()
    {
        var result = await Insert(new Product { Name = "Nail", Price = -1, TenantId = 1, CategoryId = 1 });
        result.Problem!.Kind.Should().Be(ProblemKind.Invalid);
        (await Names(caller => caller.Query<Product>())).Should().NotContain("Nail");
    }

    private async Task<string[]> Names<T>(Func<ApiCaller<ShopContext>, ApiQuery<T>> query)
        where T : class
    {
        var caller = _provider.GetRequiredService<IApi<ShopContext>>().For(new ClaimsPrincipal()).For(new Tenant(1));
        var result = await query(caller).ToListAsync(TestContext.Current.CancellationToken);
        result.Problem.Should().BeNull();
        return [.. result.Value.Select(i => i is Product p ? p.Name : ((Category)(object)i).Name).Order()];
    }

    private Task<ApiResult<Product>> Insert(Product product)
        => _provider.GetRequiredService<IApi<ShopContext>>().For(new ClaimsPrincipal()).For(new Tenant(1))
            .InsertAsync(product, TestContext.Current.CancellationToken);
}
