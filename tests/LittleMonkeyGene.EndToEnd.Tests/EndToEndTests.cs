using System.Security.Claims;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace LittleMonkeyGene.EndToEnd.Tests;

/// <summary>
/// Uses the generator the way an application does: no hook is registered by hand.
/// </summary>
public sealed class EndToEndTests : IDisposable
{
    private readonly SqliteConnection _connection = new("DataSource=:memory:");
    private readonly ServiceProvider _provider;

    public EndToEndTests()
    {
        _connection.Open();
        var services = new ServiceCollection();
        services.AddDbContext<ShopContext>(options => options.UseSqlite(_connection));
        services.AddScoped<CurrentTenant>();
        services.AddShopContextApi();
        _provider = services.BuildServiceProvider();

        using var scope = _provider.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<ShopContext>();
        context.Database.EnsureCreated();
        var tools = new Category { Name = "Tools" };
        tools.Products.Add(new Product { Name = "Hammer", TenantId = 1, Price = 10 });
        tools.Products.Add(new Product { Name = "Saw", TenantId = 1, Price = 20, Discontinued = true });
        tools.Products.Add(new Product { Name = "Drill", TenantId = 2, Price = 30 });
        context.Categories.Add(tools);
        context.SaveChanges();
    }

    public void Dispose()
    {
        _provider.Dispose();
        _connection.Dispose();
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
