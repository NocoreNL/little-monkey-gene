using System.Security.Claims;
using LittleMonkeyGene.Testing;
using Microsoft.Extensions.DependencyInjection;

namespace LittleMonkeyGene.EndToEnd.Tests;

/// <summary>
/// The host's own registration of a hook class takes precedence over the one the generated <c>Add{Context}Api</c>
/// makes, whether the host registers it before or after that call.
/// </summary>
public sealed class HookRegistrationTests : IAsyncLifetime
{
    private TestDatabase _db = null!;

    public async ValueTask InitializeAsync()
    {
        _db = await TestDatabase.CreateAsync();
        await using var provider = Build(_ => { }, _ => { });
        await using var scope = provider.CreateAsyncScope();
        var context = scope.ServiceProvider.GetRequiredService<ShopContext>();
        await context.Database.EnsureCreatedAsync();
        var tools = new Category { Name = "Tools" };
        tools.Products.Add(new Product { Name = "Hammer", TenantId = 1, Price = 10 });
        tools.Products.Add(new Product { Name = "Drill", TenantId = 2, Price = 30 });
        context.Categories.Add(tools);
        await context.SaveChangesAsync();
    }

    public async ValueTask DisposeAsync() => await (_db?.DisposeAsync() ?? ValueTask.CompletedTask);

    [Fact]
    public async Task Generated_registration_builds_the_hook_from_the_container()
    {
        await using var provider = Build(_ => { }, _ => { });

        (await ProductNamesAsync(provider)).Should().Equal("Hammer");
    }

    [Fact]
    public async Task Host_registration_before_the_generated_one_is_kept()
    {
        await using var provider = Build(services => services.AddScoped(_ => TenantTwoFilter()), _ => { });

        (await ProductNamesAsync(provider)).Should().Equal("Drill");
    }

    [Fact]
    public async Task Host_registration_after_the_generated_one_is_resolved()
    {
        await using var provider = Build(_ => { }, services => services.AddScoped(_ => TenantTwoFilter()));

        (await ProductNamesAsync(provider)).Should().Equal("Drill");
    }

    // The caller asks for tenant 1; a filter the host builds for tenant 2 shows that the host's registration ran.
    private static TenantFilter TenantTwoFilter() => new(new CurrentTenant { Id = 2 });

    private static async Task<IEnumerable<string>> ProductNamesAsync(IServiceProvider provider)
    {
        var api = provider.GetRequiredService<IApi<ShopContext>>();
        var result = await api.For(new ClaimsPrincipal()).For(new Tenant(1)).Query<Product>()
            .OrderBy(p => p.Name).ToListAsync(TestContext.Current.CancellationToken);
        return result.Value.Select(p => p.Name);
    }

    private ServiceProvider Build(Action<IServiceCollection> before, Action<IServiceCollection> after)
    {
        var services = new ServiceCollection();

        // The seed leaves every key to the database, so SQL Server keeps its IDENTITY keys.
        services.AddDbContext<ShopContext>(options => _db.Use(options, sharedConnection: true, keySequences: false));
        services.AddScoped<CurrentTenant>();
        before(services);
        services.AddShopContextApi();
        after(services);
        return services.BuildServiceProvider();
    }
}
