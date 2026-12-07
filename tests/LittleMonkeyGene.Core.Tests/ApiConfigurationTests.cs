using LittleMonkeyGene.Core.Tests.Shop;

namespace LittleMonkeyGene.Core.Tests;

public sealed class ApiConfigurationTests
{
    public static TheoryData<Action<ApiConfiguration<ShopContext>>, string> NonPropertyLambdas()
        => new()
        {
            { api => api.Hide(db => db.Set<Product>()), "db => db.Set()" },
            { api => api.NestedOnly(db => Detached.Products), "db => Detached.Products" },
            { api => api.Hide<Product>(p => p.Category.Products), "p => p.Category.Products" },
            { api => api.Hide<Product>(p => p.Name.Length), "p => Convert(p.Name.Length, Object)" },
            { api => api.Hide<Product>(p => p), "p => p" },
        };

    [Fact]
    public void Lambdas_are_parsed_into_names()
    {
        var builder = new ApiModelBuilder().Configure(static record => new ApiConfiguration<ShopContext>(record)
            .Hide(db => db.Categories)
            .NestedOnly(db => db.Products)
            .Hide<Category>(c => c.Products)
            .Hide<Product>(p => p.Price));

        var configuration = builder.Configuration;
        configuration.HiddenSets.Should().Equal(new ConfiguredSet("Categories", typeof(Category)));
        configuration.NestedOnlySets.Should().Equal(new ConfiguredSet("Products", typeof(Product)));

        // Price is a value type, so its access is wrapped in a conversion to object.
        configuration.HiddenNavigations.Should().Equal(
            new ConfiguredNavigation(typeof(Category), "Products"),
            new ConfiguredNavigation(typeof(Product), "Price"));
    }

    [Fact]
    public void Configure_calls_accumulate()
    {
        var builder = new ApiModelBuilder()
            .Configure(static record => new ApiConfiguration<ShopContext>(record).Hide(db => db.Categories))
            .Configure(static record => new ApiConfiguration<ShopContext>(record).Hide(db => db.Products));

        builder.Configuration.HiddenSets.Select(s => s.Name).Should().Equal("Categories", "Products");
    }

    [Theory]
    [MemberData(nameof(NonPropertyLambdas))]
    public void Non_property_lambda_throws(Action<ApiConfiguration<ShopContext>> configure, string lambda)
    {
        var api = new ApiConfiguration<ShopContext>(new ApiConfigurationRecord());

        var act = () => configure(api);

        act.Should().Throw<ArgumentException>()
            .Which.Message.Should().Be($"ConfigureApi: '{lambda}' is not a property of the context or entity.");
    }

    private static class Detached
    {
        public static Microsoft.EntityFrameworkCore.DbSet<Product> Products => null!;
    }
}
