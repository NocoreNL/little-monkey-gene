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
        => (await Names(new ReadRequest("Products"))).Should().Equal(["Hammer"]);

    [Fact]
    public async Task Navigation_read_applies_tenant_only()
        => (await Names(new ReadRequest("Categories", "Products"))).Should().Equal(["Hammer", "Saw"]);

    [Fact]
    public async Task Reference_navigation_is_generated()
        => (await Names(new ReadRequest("Products", "Category"))).Should().Equal(["Tools"]);

    [Fact]
    public async Task Insert_runs_generated_hooks()
    {
        var result = await Insert(new Product { Name = "  Nail ", Price = 1, TenantId = 1, CategoryId = 1 });
        result.Problem.Should().BeNull();
        (await Names(new ReadRequest("Products"))).Should().Contain("Nail");
    }

    [Fact]
    public async Task Insert_is_rejected_by_validator()
    {
        var result = await Insert(new Product { Name = "Nail", Price = -1, TenantId = 1, CategoryId = 1 });
        result.Problem!.Kind.Should().Be(ProblemKind.Invalid);
        (await Names(new ReadRequest("Products"))).Should().NotContain("Nail");
    }

    private static OperationScope Operation(IServiceProvider services)
    {
        // These tests drive the pipeline directly, so they fill the scoped tenant the way TenantContext would.
        services.GetRequiredService<CurrentTenant>().Id = 1;
        return new(services, services.GetRequiredService<ShopContext>(), new ClaimsPrincipal());
    }

    private async Task<string[]> Names(ReadRequest request)
    {
        await using var scope = _provider.CreateAsyncScope();
        var result = await scope.ServiceProvider.GetRequiredService<ApiPipeline>()
            .ReadAsync(request, Operation(scope.ServiceProvider), TestContext.Current.CancellationToken);
        result.Problem.Should().BeNull();
        return [.. result.Items.Select(i => i is Product p ? p.Name : ((Category)i).Name).Order()];
    }

    private async Task<WriteResult> Insert(Product product)
    {
        await using var scope = _provider.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<ApiPipeline>()
            .InsertAsync("Products", product, Operation(scope.ServiceProvider), TestContext.Current.CancellationToken);
    }
}
