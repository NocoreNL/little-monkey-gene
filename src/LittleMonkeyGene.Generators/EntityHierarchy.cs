using System.Runtime.CompilerServices;
using Microsoft.CodeAnalysis;

namespace LittleMonkeyGene.Generators;

/// <summary>
/// The entity types of one compilation and their base types, read only from the contexts that get generated code, in
/// either form, so that the analyzers see the same entities the generator wires. Built once per compilation.
/// </summary>
internal sealed class EntityHierarchy
{
    private static readonly ConditionalWeakTable<Compilation, EntityHierarchy> Cache = new();

    // The base classes (other than object) and interfaces of the entity types.
    private readonly HashSet<ITypeSymbol> _bases;

    private EntityHierarchy(
        List<(HashSet<string> EntityTypes, List<string> SetNames, Dictionary<string, string> Exposed)> contexts,
        HashSet<ITypeSymbol> entities,
        HashSet<ITypeSymbol> bases)
    {
        Contexts = contexts;
        Entities = entities;
        EntityNames = new HashSet<string>(contexts.SelectMany(static c => c.EntityTypes), StringComparer.Ordinal);
        _bases = bases;
    }

    /// <summary>
    /// Gets the marked contexts that get generated code: the fully qualified names of their entity types, their set
    /// names, and the set each exposed entity type is exposed through (the first set that names it, as the generator
    /// reads it).
    /// </summary>
    internal List<(HashSet<string> EntityTypes, List<string> SetNames, Dictionary<string, string> Exposed)> Contexts { get; }

    /// <summary>
    /// Gets the entity types of every marked context that gets generated code.
    /// </summary>
    internal HashSet<ITypeSymbol> Entities { get; }

    /// <summary>
    /// Gets the fully qualified names of the entity types of every marked context that gets generated code.
    /// </summary>
    internal HashSet<string> EntityNames { get; }

    /// <summary>
    /// Returns the entity hierarchy of a compilation, built on first use.
    /// </summary>
    internal static EntityHierarchy For(Compilation compilation)
        => Cache.GetValue(compilation, Build);

    /// <summary>
    /// Lists the base types of an entity type: every base class, <see cref="object"/> included, from the nearest up,
    /// then every interface. A pure function of the entity, so that a context can be read without the compilation's
    /// hierarchy.
    /// </summary>
    /// <param name="entity">The entity type.</param>
    /// <returns>The base classes, then the interfaces.</returns>
    internal static IEnumerable<INamedTypeSymbol> BaseTypesIncludingObject(INamedTypeSymbol entity)
    {
        for (var current = entity.BaseType; current is not null; current = current.BaseType)
        {
            yield return current;
        }

        foreach (var implemented in entity.AllInterfaces)
        {
            yield return implemented;
        }
    }

    /// <summary>
    /// Tells whether a type can hold an entity: an entity type of a marked context, a class derived from one, or a base
    /// class (other than <see cref="object"/>) or interface of one. This mirrors the core's <c>EntityCarriage</c>.
    /// </summary>
    internal bool IsEntityLike(ITypeSymbol type)
    {
        if (_bases.Contains(type))
        {
            return true;
        }

        for (var current = type; current is not null; current = current.BaseType)
        {
            if (Entities.Contains(current))
            {
                return true;
            }
        }

        return false;
    }

    private static EntityHierarchy Build(Compilation compilation)
    {
        var contexts = new List<(HashSet<string> EntityTypes, List<string> SetNames, Dictionary<string, string> Exposed)>();
        var entities = new HashSet<ITypeSymbol>(SymbolEqualityComparer.Default);
        var bases = new HashSet<ITypeSymbol>(SymbolEqualityComparer.Default);

        // The contexts that get generated code, in either form: a context declared by an API class may live in another
        // assembly, and a declaration the drop rule refuses counts for nothing, as the generator writes nothing for it.
        foreach (var (_, context) in ContextDeclarations.Generated(compilation))
        {
            var sets = context.EntitySets().ToList();
            contexts.Add((
                new HashSet<string>(sets.Select(static s => s.Entity.FullName()), StringComparer.Ordinal),
                sets.Select(static s => s.SetName).ToList(),
                ModelReader.ExposedEntities(context, out _).ToDictionary(static s => s.Entity.FullName(), static s => s.SetName, StringComparer.Ordinal)));
            foreach (var (_, entity) in sets)
            {
                entities.Add(entity);

                // Object is left out: every type is an object, so IsEntityLike would match everything.
                bases.UnionWith(BaseTypesIncludingObject(entity).Where(static t => t.SpecialType != SpecialType.System_Object));
            }
        }

        return new EntityHierarchy(contexts, entities, bases);
    }
}
