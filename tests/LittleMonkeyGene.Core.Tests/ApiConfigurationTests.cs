using System.Runtime.CompilerServices;
using LittleMonkeyGene.Core.Tests.Shop;
using Microsoft.EntityFrameworkCore;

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
            { api => api.Hide(db => (DbSet<Product>)db.Products), "db => Convert(db.Products, DbSet`1)" },
            { api => api.Hide<Product>(p => (object)(long)p.TenantId), "p => Convert(Convert(p.TenantId, Int64), Object)" },
            { api => api.Hide<StrongBox<Category>>(b => b.Value), "b => b.Value" },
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
        configuration.HiddenMembers.Should().Equal(
            new ConfiguredMember(typeof(Category), "Products"),
            new ConfiguredMember(typeof(Product), "Price"));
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
    [MemberData(nameof(NonPropertyLambdas), DisableDiscoveryEnumeration = true)]
    public void Non_property_lambda_throws(Action<ApiConfiguration<ShopContext>> configure, string lambda)
    {
        var api = new ApiConfiguration<ShopContext>(new ApiConfigurationRecord());

        var act = () => configure(api);

        act.Should().Throw<ArgumentException>()
            .Which.Message.Should().Be($"ConfigureApi: '{lambda}' is not a property of the context or entity.");
    }

    [Fact]
    public void Captured_variable_is_refused()
    {
        var api = new ApiConfiguration<ShopContext>(new ApiConfigurationRecord());
        var product = new Product();

        var act = () => api.Hide<Product>(p => product.Category);

        act.Should().Throw<ArgumentException>()
            .Which.Message.Should().StartWith("ConfigureApi: 'p => value(").And.EndWith(".product.Category' is not a property of the context or entity.");
    }

    private static class Detached
    {
        public static DbSet<Product> Products => null!;
    }
}
