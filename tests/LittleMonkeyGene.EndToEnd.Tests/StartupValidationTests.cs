using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace LittleMonkeyGene.EndToEnd.Tests;

/// <summary>
/// The generated startup check of an in-process-only host.
/// </summary>
public sealed class StartupValidationTests
{
    [Fact]
    public void Validate_api_uses_the_factory_when_only_a_factory_is_registered()
    {
        // A factory written by hand: AddDbContextFactory also registers the context as scoped, which would hide the difference.
        var services = new ServiceCollection();
        services.AddSingleton<IDbContextFactory<ShopContext>, ModelOnlyFactory>();
        services.AddShopContextApi();
        using var provider = services.BuildServiceProvider();

        var validate = () => provider.ValidateShopContextApi();

        validate.Should().NotThrow();
    }

    [Fact]
    public void The_generated_model_records_its_context()
    {
        var hold = () => new ContextModel<ShopContext>(ShopContextApi.BuildModel());

        hold.Should().NotThrow();
    }

    // Model only: no query reaches the database, so the provider does not matter.
    private sealed class ModelOnlyFactory : IDbContextFactory<ShopContext>
    {
        public ShopContext CreateDbContext()
            => new(new DbContextOptionsBuilder<ShopContext>().UseSqlite("DataSource=:memory:").Options);
    }
}
