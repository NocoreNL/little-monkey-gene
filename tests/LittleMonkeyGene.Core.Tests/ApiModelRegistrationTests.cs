using LittleMonkeyGene.Core.Tests.Sales;
using LittleMonkeyGene.Core.Tests.Shop;
using Microsoft.Extensions.DependencyInjection;

namespace LittleMonkeyGene.Core.Tests;

public sealed class ApiModelRegistrationTests
{
    [Fact]
    public void Two_contexts_get_a_model_each()
    {
        var shop = ApiModelBuilder.For<ShopContext>().Build();
        var sales = ApiModelBuilder.For<SalesContext>().Build();
        using var provider = new ServiceCollection()
            .AddApiModel<ShopContext>(() => shop)
            .AddApiModel<SalesContext>(() => sales)
            .BuildServiceProvider();

        provider.GetRequiredService<ContextModel<ShopContext>>().Model.Should().BeSameAs(shop);
        provider.GetRequiredService<ContextModel<SalesContext>>().Model.Should().BeSameAs(sales);
    }

    [Fact]
    public void Same_context_twice_keeps_the_first_model()
    {
        var first = ApiModelBuilder.For<ShopContext>().Build();
        using var provider = new ServiceCollection()
            .AddApiModel<ShopContext>(() => first)
            .AddApiModel<ShopContext>(Empty)
            .BuildServiceProvider();

        provider.GetRequiredService<ContextModel<ShopContext>>().Model.Should().BeSameAs(first);
    }

    [Fact]
    public void A_model_built_for_another_context_fails_when_resolved()
    {
        using var provider = new ServiceCollection()
            .AddApiModel<ShopContext>(() => ApiModelBuilder.For<SalesContext>().Build())
            .BuildServiceProvider();

        var resolve = () => provider.GetRequiredService<ContextModel<ShopContext>>();

        resolve.Should().Throw<InvalidOperationException>()
            .WithMessage("The API model was built for SalesContext; it cannot serve ShopContext.");
    }

    [Fact]
    public void An_ApiModel_the_host_registers_itself_is_not_used()
    {
        var own = ApiModelBuilder.For<ShopContext>().Build();
        var generated = ApiModelBuilder.For<ShopContext>().Build();
        using var provider = new ServiceCollection()
            .AddSingleton(own)
            .AddApiModel<ShopContext>(() => generated)
            .AddSingleton(own)
            .BuildServiceProvider();

        provider.GetRequiredService<ContextModel<ShopContext>>().Model.Should().BeSameAs(generated);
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
