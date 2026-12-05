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
        var result = await api.For(new ClaimsPrincipal()).For(new Tenant(1)).Query<Product>().OrderBy(p => p.Name).ToListAsync(TestContext.Current.CancellationToken);
        result.Value.Select(p => p.Name).Should().Equal("Hammer");
    }

    [Fact]
    public async Task Missing_required_value_throws_naming_the_class()
    {
        var api = _provider.GetRequiredService<IApi<ShopContext>>();

        // The analyzer rightly warns about this chain; the test exists to see the run-time check as well.
#pragma warning disable LMG017
        var act = async () => await api.For(new ClaimsPrincipal()).Query<Product>().ToListAsync(TestContext.Current.CancellationToken);
#pragma warning restore LMG017

        (await act.Should().ThrowAsync<InvalidOperationException>()).WithMessage("*TenantContext*");
    }

    [Fact]
    public async Task Optional_class_can_be_left_out_and_runs_when_its_value_is_passed()
    {
        var api = _provider.GetRequiredService<IApi<ShopContext>>();
        var before = RegionContext.Applied;

        await api.For(new ClaimsPrincipal()).For(new Tenant(1)).Query<Product>().ToListAsync(TestContext.Current.CancellationToken);
        RegionContext.Applied.Should().Be(before);

        await api.For(new ClaimsPrincipal()).For(new Tenant(1)).For(new Region("EU")).Query<Product>().ToListAsync(TestContext.Current.CancellationToken);
        RegionContext.Applied.Should().Be(before + 1);
    }

    [Fact]
    public async Task Generated_registration_runs_an_update_hook()
    {
        var api = _provider.GetRequiredService<IApi<ShopContext>>();
        var caller = api.For(new ClaimsPrincipal()).For(new Tenant(1));
        var key = (await caller.Query<Product>().OrderBy(p => p.Name).ToListAsync(TestContext.Current.CancellationToken)).Value.Single().Id;

        var result = await caller.UpdateAsync<Product>(key, c => c.Set(p => p.Name, "  Mallet  "), cancellationToken: TestContext.Current.CancellationToken);

        result.Value.Item.Name.Should().Be("Mallet");
    }
}
