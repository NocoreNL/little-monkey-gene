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
