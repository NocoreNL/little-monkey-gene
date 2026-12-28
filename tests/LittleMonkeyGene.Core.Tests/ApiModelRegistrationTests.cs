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

    [Fact]
    public void Update_and_delete_hooks_are_registered_in_order()
    {
        var model = new ApiModelBuilder().Entity<Product>("Products", p => p
            .BeforeUpdate<UpdateB>(order: 1)
            .BeforeUpdate<UpdateA>(order: 0)
            .AroundUpdate<UpdateA>()
            .AfterUpdate<UpdateA>()
            .AfterUpdateCommitted<UpdateA>()
            .BeforeDelete<DeleteA>()
            .AroundDelete<DeleteA>()
            .AfterDelete<DeleteA>()
            .AfterDeleteCommitted<DeleteA>()).Build();

        var binding = (EntityBinding<Product>)model.FindEntity("Products")!;

        binding.UpdateHooks.Before.Entries.Select(e => e.HookType).Should().Equal(typeof(UpdateA), typeof(UpdateB));
        binding.UpdateHooks.Around.Count.Should().Be(1);
        binding.UpdateHooks.After.Count.Should().Be(1);
        binding.UpdateHooks.Committed.Count.Should().Be(1);
        binding.DeleteHooks.Before.Count.Should().Be(1);
        binding.DeleteHooks.Around.Count.Should().Be(1);
        binding.DeleteHooks.After.Count.Should().Be(1);
        binding.DeleteHooks.Committed.Count.Should().Be(1);
        binding.UpdateHooks.Any.Should().BeTrue();
        binding.DeleteHooks.Any.Should().BeTrue();
    }

    [Fact]
    public void A_binding_without_update_or_delete_hooks_reports_none()
    {
        var model = new ApiModelBuilder().Entity<Product>("Products", p => p.AfterDelete<DeleteA>()).Build();

        var binding = model.FindEntity("Products")!;

        binding.UpdateHooks.Any.Should().BeFalse();
        binding.DeleteHooks.Any.Should().BeTrue();
    }

    [Fact]
    public void FindEntity_of_T_returns_the_typed_binding()
    {
        var model = new ApiModelBuilder().Entity<Product>("Products", _ => { }).Build();

        var binding = model.FindEntity<Product>();

        binding.Should().BeSameAs(model.FindEntity<Product>()).And.BeOfType<EntityBinding<Product>>();
    }

    [Fact]
    public void FindEntity_of_T_of_an_unregistered_type_is_null()
    {
        var model = new ApiModelBuilder().Entity<Product>("Products", _ => { }).Build();

        model.FindEntity<Category>().Should().BeNull();
    }

    private static ApiModel Empty() => ApiModelBuilder.For<ShopContext>().Build();

    private sealed class UpdateA : IBeforeUpdate<Product>, IAroundUpdate<Product>, IAfterUpdate<Product>, IAfterUpdateCommitted<Product>
    {
        public ValueTask<HookResult> BeforeUpdate(Product item, WriteContext<Product> context) => ValueTask.FromResult(HookResult.Continue);

        public ValueTask<HookResult> AroundUpdate(Product item, WriteContext<Product> context, WriteStep next) => next();

        public ValueTask<HookResult> AfterUpdate(Product item, WriteContext<Product> context) => ValueTask.FromResult(HookResult.Continue);

        public ValueTask AfterUpdateCommitted(Product item, WriteContext<Product> context) => ValueTask.CompletedTask;
    }

    private sealed class UpdateB : IBeforeUpdate<Product>
    {
        public ValueTask<HookResult> BeforeUpdate(Product item, WriteContext<Product> context) => ValueTask.FromResult(HookResult.Continue);
    }

    private sealed class DeleteA : IBeforeDelete<Product>, IAroundDelete<Product>, IAfterDelete<Product>, IAfterDeleteCommitted<Product>
    {
        public ValueTask<HookResult> BeforeDelete(Product item, WriteContext<Product> context) => ValueTask.FromResult(HookResult.Continue);

        public ValueTask<HookResult> AroundDelete(Product item, WriteContext<Product> context, WriteStep next) => next();

        public ValueTask<HookResult> AfterDelete(Product item, WriteContext<Product> context) => ValueTask.FromResult(HookResult.Continue);

        public ValueTask AfterDeleteCommitted(Product item, WriteContext<Product> context) => ValueTask.CompletedTask;
    }
}
