using Microsoft.CodeAnalysis;
using static LittleMonkeyGene.Generators.Tests.GeneratorHarness;

namespace LittleMonkeyGene.Generators.Tests;

/// <summary>
/// The one entity hierarchy of a compilation: built only from the contexts that get generated code.
/// </summary>
public class EntityHierarchyTests
{
    private const string Thing = "namespace Shop { public class Thing { public int Id { get; set; } } }";

    [Fact]
    public void BaseTypesIncludingObject_lists_object_the_base_classes_and_the_interfaces()
    {
        var compilation = Compile("namespace Zoo { public interface ILiving { } public interface INamed { } public class Animal : ILiving { } public class Mammal : Animal, INamed { } public class Dog : Mammal { } }");
        var dog = compilation.GetTypeByMetadataName("Zoo.Dog")!;

        var names = EntityHierarchy.BaseTypesIncludingObject(dog).Select(static t => t.FullName());

        names.Should().Equal("global::Zoo.Mammal", "global::Zoo.Animal", "object", "global::Zoo.ILiving", "global::Zoo.INamed");
    }

    [Fact]
    public void IsEntityLike_is_false_for_object()
    {
        var compilation = Compile(Model);
        var hierarchy = EntityHierarchy.For(compilation);

        hierarchy.IsEntityLike(compilation.GetSpecialType(SpecialType.System_Object)).Should().BeFalse();
        hierarchy.IsEntityLike(compilation.GetTypeByMetadataName("Shop.ITenantOwned")!).Should().BeTrue();
    }

    [Fact]
    public void A_private_contexts_entities_are_absent()
    {
        var compilation = Compile(Model, Thing, "namespace Shop { public class Outer { [ApiContext] private class Db : DbContext { public DbSet<Thing> Things => Set<Thing>(); } } }");

        AssertOnlyTheShop(compilation);
    }

    [Fact]
    public void A_generic_contexts_entities_are_absent()
    {
        var compilation = Compile(Model, Thing, "namespace Shop { [ApiContext] public class Db<T> : DbContext { public DbSet<Thing> Things => Set<Thing>(); } }");

        AssertOnlyTheShop(compilation);
    }

    [Fact]
    public void Each_context_has_its_name_entities_and_base_types()
    {
        var compilation = Compile(SharedSupplier);
        var hierarchy = EntityHierarchy.For(compilation);
        var tenantOwned = compilation.GetTypeByMetadataName("ITenantOwned")!;
        var product = compilation.GetTypeByMetadataName("Product")!;
        var animal = compilation.GetTypeByMetadataName("Animal")!;

        hierarchy.Contexts.Select(static c => (c.Context, c.Name)).Should().BeEquivalentTo([("global::ShopContext", "ShopContext"), ("global::ZooContext", "ZooContext")]);
        var shop = hierarchy.Contexts.Single(static c => c.Name == "ShopContext");
        var zoo = hierarchy.Contexts.Single(static c => c.Name == "ZooContext");
        shop.EntityTypes.Should().BeEquivalentTo("global::Product", "global::Supplier");
        shop.SetNames.Should().Equal("Products", "Suppliers");
        shop.Exposed.Should().BeEquivalentTo(new Dictionary<string, string> { ["global::Product"] = "Products", ["global::Supplier"] = "Suppliers" });
        shop.Entities.Select(static t => t.FullName()).Should().BeEquivalentTo("global::Product", "global::Supplier");
        shop.BaseTypes.Select(static t => t.FullName()).Should().Equal("global::ITenantOwned");
        shop.IsEntityLike(product).Should().BeTrue();
        shop.IsEntityLike(tenantOwned).Should().BeTrue();
        shop.IsEntityLike(animal).Should().BeFalse();
        zoo.EntityTypes.Should().BeEquivalentTo("global::Animal", "global::Supplier");
        zoo.Entities.Select(static t => t.FullName()).Should().BeEquivalentTo("global::Animal", "global::Supplier");
        zoo.IsEntityLike(animal).Should().BeTrue();
        zoo.IsEntityLike(product).Should().BeFalse();
        hierarchy.EntityNames.Should().BeEquivalentTo("global::Product", "global::Supplier", "global::Animal");
        hierarchy.IsEntityLike(product).Should().BeTrue();
        hierarchy.IsEntityLike(animal).Should().BeTrue();
    }

    private static void AssertOnlyTheShop(Compilation compilation)
    {
        var hierarchy = EntityHierarchy.For(compilation);
        var thing = compilation.GetTypeByMetadataName("Shop.Thing")!;

        hierarchy.Contexts.Should().ContainSingle();
        hierarchy.EntityNames.Should().BeEquivalentTo("global::Shop.Category", "global::Shop.Product");
        hierarchy.Entities.Should().NotContain(thing);
        hierarchy.IsEntityLike(thing).Should().BeFalse();
    }
}
