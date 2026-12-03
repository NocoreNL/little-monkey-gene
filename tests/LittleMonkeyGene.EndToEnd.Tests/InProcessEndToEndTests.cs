using System.Security.Claims;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace LittleMonkeyGene.EndToEnd.Tests;

/// <summary>
/// Uses the in-process API through the wiring the generator emits.
/// </summary>
public sealed class InProcessEndToEndTests : IDisposable
{
    private readonly SqliteConnection _connection = new("DataSource=:memory:");
    private readonly ServiceProvider _provider;

    public InProcessEndToEndTests()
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
    public async Task Query_through_generated_wiring()
    {
        var api = _provider.GetRequiredService<IApi<ShopContext>>();
        var result = await api.For(new ClaimsPrincipal()).With(new Tenant(1)).Query<Product>().OrderBy(p => p.Name).ToListAsync(TestContext.Current.CancellationToken);
        result.Value.Select(p => p.Name).Should().Equal("Hammer");
    }
}
