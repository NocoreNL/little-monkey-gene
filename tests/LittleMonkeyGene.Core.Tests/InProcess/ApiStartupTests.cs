using LittleMonkeyGene.Core.Tests.Shop;
using LittleMonkeyGene.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace LittleMonkeyGene.Core.Tests.InProcess;

/// <summary>
/// The startup check the generated code calls, on a host that registers the hook table by hand without the
/// in-process API, so that no bootstrap is registered.
/// </summary>
public sealed class ApiStartupTests
{
    [Fact]
    public void Validate_without_the_in_process_api_refuses_an_invalid_model()
    {
        using var provider = Provider(ApiModelBuilder.For<ShopContext>()
            .Entity<Category>("Categories", _ => { })
            .Entity<Product>("Products", _ => { })
            .Collection<Category, Product>("Wares", c => c.Products)
            .Build());

        var validate = () => ApiStartup.Validate<ShopContext>(provider);

        validate.Should().Throw<ApiModelValidationException>()
            .WithMessage("*Category.Wares is not a navigation in the model.*");
    }

    [Fact]
    public void Validate_without_the_in_process_api_accepts_a_valid_model()
    {
        using var provider = Provider(ApiModelBuilder.For<ShopContext>()
            .Entity<Category>("Categories", _ => { })
            .Entity<Product>("Products", _ => { })
            .Build());

        var validate = () => ApiStartup.Validate<ShopContext>(provider);

        validate.Should().NotThrow();
        provider.GetService<ContextBootstrap<ShopContext>>().Should().BeNull();
    }

    // Model only: no query reaches the database, so the provider does not matter.
    private static ServiceProvider Provider(ApiModel model)
        => new ServiceCollection()
            .AddScoped(_ => new ShopContext(new DbContextOptionsBuilder<ShopContext>().UseSqlite("DataSource=:memory:").Options))
            .AddTestModel<ShopContext>(model)
            .BuildServiceProvider();
}
