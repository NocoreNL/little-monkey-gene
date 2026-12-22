using LittleMonkeyGene.Core.Tests.Shop;
using Microsoft.EntityFrameworkCore;
using Hound = LittleMonkeyGene.Core.Tests.ConfiguredHierarchyTests.Hound;
using Keeper = LittleMonkeyGene.Core.Tests.ConfiguredHierarchyTests.Keeper;
using Pet = LittleMonkeyGene.Core.Tests.ConfiguredHierarchyTests.Pet;

namespace LittleMonkeyGene.Core.Tests;

/// <summary>
/// <see cref="ApiModelBuilder.Sets"/> registers entity sets and navigations from descriptor entries, and
/// <see cref="ApiModelBuilder.Entity{T}(Action{EntityBuilder{T}})"/> adds hooks to a set registered that way.
/// </summary>
public sealed class ApiModelSetsTests
{
    private static IReadOnlyList<EntitySetEntry> ShopEntries { get; } =
    [
        new EntitySetEntry<Category>(
            "Categories",
            null,
            null,
            [],
            [new CollectionEntry<Category, Product>("Products", e => e.Products, e => e.Products)]),
        new EntitySetEntry<Product>(
            "Products",
            null,
            null,
            [],
            [new ReferenceEntry<Product, Category>("Category", e => e.Category, e => e.Category)]),
    ];

    private static IReadOnlyList<EntitySetEntry> HierarchyEntries { get; } =
    [
        new EntitySetEntry<Keeper>(
            "Keepers",
            null,
            null,
            [],
            [new CollectionEntry<Keeper, Pet>("Pets", k => k.Pets, k => k.Pets)]),
        new EntitySetEntry<Pet>(
            "Pets",
            null,
            null,
            [],
            [new ReferenceEntry<Pet, Keeper>("Owner", p => p.Owner, p => p.Owner)]),
        new EntitySetEntry<Hound>(
            "Hounds",
            null,
            null,
            [],
            [new ReferenceEntry<Hound, Keeper>("Owner", h => h.Owner, h => h.Owner)]),
    ];

    [Fact]
    public void Sets_registers_every_entry_under_its_name()
    {
        var model = new ApiModelBuilder().Sets(ShopEntries).Build();

        model.FindEntity("Categories").Should().NotBeNull();
        model.FindEntity("Products").Should().NotBeNull();
        model.FindEntity(typeof(Product))!.SetName.Should().Be("Products");
    }

    [Fact]
    public void Sets_registers_every_navigation_with_its_kind_and_target()
    {
        var model = new ApiModelBuilder().Sets(ShopEntries).Build();

        model.CanNavigate(typeof(Category), "Products", typeof(Product), isCollection: true).Should().BeTrue();
        model.CanNavigate(typeof(Product), "Category", typeof(Category), isCollection: false).Should().BeTrue();
    }

    [Fact]
    public void A_model_from_entries_matches_the_same_model_registered_by_hand()
    {
        var fromEntries = new ApiModelBuilder().Sets(ShopEntries).Build();
        var byHand = new ApiModelBuilder()
            .Entity<Category>("Categories", _ => { })
            .Entity<Product>("Products", _ => { })
            .Collection<Category, Product>("Products", c => c.Products)
            .Reference<Product, Category>("Category", p => p.Category)
            .Build();

        foreach (var type in new[] { typeof(Category), typeof(Product) })
        {
            fromEntries.FindEntity(type)!.SetName.Should().Be(byHand.FindEntity(type)!.SetName);
        }

        (Type Parent, string Name, Type Child, bool IsCollection)[] navigations =
        [
            (typeof(Category), "Products", typeof(Product), true),
            (typeof(Product), "Category", typeof(Category), false),
        ];
        foreach (var (parent, name, child, isCollection) in navigations)
        {
            fromEntries.CanNavigate(parent, name, child, isCollection)
                .Should().Be(byHand.CanNavigate(parent, name, child, isCollection));
            var a = fromEntries.FindNavigation(parent, name)!;
            var b = byHand.FindNavigation(parent, name)!;
            a.IsCollection.Should().Be(b.IsCollection);
            a.ChildType.Should().Be(b.ChildType);
        }
    }

    [Fact]
    public void Entity_with_configure_adds_hooks_to_the_registered_set()
    {
        var model = new ApiModelBuilder()
            .Sets(ShopEntries)
            .Entity<Product>(e => e.BeforeInsert<RecordingHook>())
            .Build();

        var hooks = model.FindEntity<Product>()!.InsertHooks;
        hooks.Before.Entries.Select(h => h.HookType).Should().Equal(typeof(RecordingHook));
    }

    [Fact]
    public void Entity_with_configure_before_its_set_throws()
    {
        var builder = new ApiModelBuilder();

        var configure = () => builder.Entity<Product>(e => e.BeforeInsert<RecordingHook>());

        configure.Should().Throw<InvalidOperationException>()
            .WithMessage("Product has no entity set yet; register the sets before the hooks of their entities.");
    }

    [Fact]
    public void Entity_with_configure_twice_adds_both()
    {
        var model = new ApiModelBuilder()
            .Sets(ShopEntries)
            .Entity<Product>(e => e.BeforeInsert<RecordingHook>())
            .Entity<Product>(e => e.BeforeInsert<OtherHook>())
            .Build();

        var hooks = model.FindEntity<Product>()!.InsertHooks;
        hooks.Before.Entries.Select(h => h.HookType).Should().BeEquivalentTo([typeof(RecordingHook), typeof(OtherHook)]);
    }

    [Fact]
    public void The_same_entries_twice_are_refused_at_build_like_the_same_set_twice_by_hand()
    {
        var twice = () => new ApiModelBuilder().Sets(ShopEntries).Sets(ShopEntries).Build();
        var byHand = () => new ApiModelBuilder()
            .Entity<Category>("Categories", _ => { })
            .Entity<Product>("Products", _ => { })
            .Collection<Category, Product>("Products", e => e.Products)
            .Reference<Product, Category>("Category", e => e.Category)
            .Entity<Category>("Categories", _ => { })
            .Entity<Product>("Products", _ => { })
            .Collection<Category, Product>("Products", e => e.Products)
            .Reference<Product, Category>("Category", e => e.Category)
            .Build();

        var expected = byHand.Should().Throw<InvalidOperationException>().Which.Message;

        twice.Should().Throw<InvalidOperationException>().Which.Message.Should().Be(expected);
    }

    [Fact]
    public void A_hidden_inherited_navigation_from_entries_is_hidden_as_before()
    {
        var model = new ApiModelBuilder()
            .Sets(HierarchyEntries)
            .Configure(static r => ApiConfiguration.Run<HidePetOwnerContext>(r))
            .Build();

        model.FindNavigation(typeof(Pet), "Owner").Should().BeNull();
        model.FindNavigation(typeof(Hound), "Owner").Should().BeNull();
        model.CanNavigate(typeof(Pet), "Owner", typeof(Keeper), isCollection: false).Should().BeFalse();
        model.CanNavigate(typeof(Hound), "Owner", typeof(Keeper), isCollection: false).Should().BeFalse();
        model.ConfiguredOmissions.OmitsNavigation(typeof(Pet), "Owner", typeof(Keeper)).Should().BeTrue();
        model.ConfiguredOmissions.OmitsNavigation(typeof(Hound), "Owner", typeof(Keeper)).Should().BeTrue();
        model.FindNavigation(typeof(Keeper), "Pets").Should().NotBeNull();
    }

    private sealed class HidePetOwnerContext(DbContextOptions<HidePetOwnerContext> options) : DbContext(options), IConfigureApi<HidePetOwnerContext>
    {
        public static void ConfigureApi(ApiConfiguration<HidePetOwnerContext> api) => api.Hide<Pet>(p => p.Owner);
    }

    private sealed class RecordingHook : IBeforeInsert<Product>
    {
        public ValueTask<HookResult> BeforeInsert(Product item, WriteContext<Product> context) => HookResult.Continue;
    }

    private sealed class OtherHook : IBeforeInsert<Product>
    {
        public ValueTask<HookResult> BeforeInsert(Product item, WriteContext<Product> context) => HookResult.Continue;
    }
}
