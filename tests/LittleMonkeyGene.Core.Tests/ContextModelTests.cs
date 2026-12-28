using LittleMonkeyGene.Core.Tests.Sales;
using LittleMonkeyGene.Core.Tests.Shop;
using LittleMonkeyGene.Testing;
using Microsoft.Extensions.DependencyInjection;

namespace LittleMonkeyGene.Core.Tests;

public sealed class ContextModelTests
{
    [Fact]
    public void A_model_built_for_its_context_is_held()
    {
        var model = ApiModelBuilder.For<ShopContext>().Build();

        new ContextModel<ShopContext>(model).Model.Should().BeSameAs(model);
    }

    [Fact]
    public void A_model_built_for_another_context_is_refused()
    {
        var model = ApiModelBuilder.For<SalesContext>().Build();

        var hold = () => new ContextModel<ShopContext>(model);

        hold.Should().Throw<InvalidOperationException>().WithMessage(
            "The API model was built for SalesContext; it cannot serve ShopContext.");
    }

    [Fact]
    public void A_model_built_without_a_context_is_refused()
    {
        var model = new ApiModelBuilder().Build();

        var hold = () => new ContextModel<ShopContext>(model);

        hold.Should().Throw<InvalidOperationException>().WithMessage(
            "The API model was built for no context; it cannot serve ShopContext.");
    }

    [Fact]
    public void A_null_model_is_refused()
    {
        var hold = () => new ContextModel<ShopContext>(null!);

        hold.Should().Throw<ArgumentNullException>().WithParameterName("model");
    }

    [Fact]
    public void For_records_the_context()
    {
        ApiModelBuilder.For<ShopContext>().Build().ContextType.Should().Be<ShopContext>();
    }

    [Fact]
    public void The_test_helper_lets_the_last_registration_win()
    {
        var first = ApiModelBuilder.For<ShopContext>().Build();
        var second = ApiModelBuilder.For<ShopContext>().Build();
        using var provider = new ServiceCollection()
            .AddTestModel<ShopContext>(first)
            .AddTestModel<ShopContext>(second)
            .BuildServiceProvider();

        provider.GetRequiredService<ContextModel<ShopContext>>().Model.Should().BeSameAs(second);
        provider.GetRequiredService<ApiModel>().Should().BeSameAs(second);
    }

    [Fact]
    public void The_test_helper_builds_the_model_for_its_context()
    {
        using var provider = new ServiceCollection()
            .AddTestModel<ShopContext>(b => b.Entity<Product>("Products", _ => { }))
            .BuildServiceProvider();

        var model = provider.GetRequiredService<ContextModel<ShopContext>>().Model;
        model.ContextType.Should().Be<ShopContext>();
        model.Entities.Should().ContainSingle(e => e.SetName == "Products");
    }
}
