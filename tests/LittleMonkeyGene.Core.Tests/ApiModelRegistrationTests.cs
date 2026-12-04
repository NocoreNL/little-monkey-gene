using LittleMonkeyGene.Core.Tests.Sales;
using LittleMonkeyGene.Core.Tests.Shop;
using Microsoft.Extensions.DependencyInjection;

namespace LittleMonkeyGene.Core.Tests;

public sealed class ApiModelRegistrationTests
{
    [Fact]
    public void Second_context_is_refused_with_both_names()
    {
        var services = new ServiceCollection().AddApiModel<ShopContext>(Empty);

        var add = () => services.AddApiModel<SalesContext>(Empty);

        add.Should().Throw<InvalidOperationException>().WithMessage(
            "The API model of ShopContext is already registered. One application serves one context marked [ApiContext]; SalesContext cannot be added as well.");
    }

    [Fact]
    public void Same_context_twice_keeps_the_first_model()
    {
        var first = new ApiModelBuilder().Build();
        using var provider = new ServiceCollection()
            .AddApiModel<ShopContext>(() => first)
            .AddApiModel<ShopContext>(Empty)
            .BuildServiceProvider();

        provider.GetRequiredService<ApiModel>().Should().BeSameAs(first);
    }

    [Fact]
    public void A_model_the_host_registered_itself_is_left_alone()
    {
        var own = new ApiModelBuilder().Build();
        using var provider = new ServiceCollection()
            .AddSingleton(own)
            .AddApiModel<ShopContext>(Empty)
            .BuildServiceProvider();

        provider.GetRequiredService<ApiModel>().Should().BeSameAs(own);
    }

    [Fact]
    public void A_model_the_host_registers_afterwards_wins()
    {
        var own = new ApiModelBuilder().Build();
        using var provider = new ServiceCollection()
            .AddApiModel<ShopContext>(Empty)
            .AddSingleton(own)
            .BuildServiceProvider();

        provider.GetRequiredService<ApiModel>().Should().BeSameAs(own);
    }

    private static ApiModel Empty() => new ApiModelBuilder().Build();
}
