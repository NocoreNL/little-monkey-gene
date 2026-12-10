using System.Runtime.CompilerServices;
using Microsoft.CodeAnalysis;

namespace LittleMonkeyGene.Generators;

/// <summary>
/// The entity types of the marked contexts of one compilation, as the operation type check and the operation analyzer
/// need them. Built once per compilation.
/// </summary>
internal sealed class EntityTypes
{
    private static readonly ConditionalWeakTable<Compilation, EntityTypes> Cache = new();

    // The base classes (other than object) and interfaces of the entity types.
    private readonly HashSet<ITypeSymbol> _bases;

    private EntityTypes(List<(HashSet<string> EntityTypes, List<string> SetNames, Dictionary<string, string> Exposed)> contexts, HashSet<ITypeSymbol> entities)
    {
        Contexts = contexts;
        Entities = entities;
        EntityNames = new HashSet<string>(contexts.SelectMany(static c => c.EntityTypes), StringComparer.Ordinal);
        _bases = new HashSet<ITypeSymbol>(SymbolEqualityComparer.Default);
        foreach (var entity in entities)
        {
            for (var current = entity.BaseType; current is not null && current.SpecialType != SpecialType.System_Object; current = current.BaseType)
            {
                _bases.Add(current);
            }

            _bases.UnionWith(entity.AllInterfaces);
        }
    }

    /// <summary>
    /// Gets the marked contexts that get generated code: the fully qualified names of their entity types, their set
    /// names, and the set each exposed entity type is exposed through (the first set that names it, as the generator
    /// reads it).
    /// </summary>
    internal List<(HashSet<string> EntityTypes, List<string> SetNames, Dictionary<string, string> Exposed)> Contexts { get; }

    /// <summary>
    /// Gets the entity types of every marked context.
    /// </summary>
    internal HashSet<ITypeSymbol> Entities { get; }

    /// <summary>
    /// Gets the fully qualified names of the entity types of every marked context.
    /// </summary>
    internal HashSet<string> EntityNames { get; }

    /// <summary>
    /// Returns the entity types of a compilation, built on first use.
    /// </summary>
    internal static EntityTypes For(Compilation compilation)
        => Cache.GetValue(compilation, Build);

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

    private static EntityTypes Build(Compilation compilation)
    {
        var contexts = new List<(HashSet<string> EntityTypes, List<string> SetNames, Dictionary<string, string> Exposed)>();
        var entities = new HashSet<ITypeSymbol>(SymbolEqualityComparer.Default);
        var pending = new Stack<INamespaceOrTypeSymbol>();
        pending.Push(compilation.Assembly.GlobalNamespace);
        while (pending.Count > 0)
        {
            foreach (var member in pending.Pop().GetMembers())
            {
                if (member is INamespaceOrTypeSymbol container)
                {
                    pending.Push(container);
                }

                if (member is INamedTypeSymbol type
                    && type.GetAttributes().Any(static a => a.AttributeClass?.ToDisplayString() == KnownNames.ApiContextAttribute)
                    && ModelReader.GetsGeneratedCode(type))
                {
                    var sets = type.EntitySets().ToList();
                    contexts.Add((
                        new HashSet<string>(sets.Select(static s => s.Entity.FullName()), StringComparer.Ordinal),
                        sets.Select(static s => s.SetName).ToList(),
                        ModelReader.ExposedEntities(type, out _).ToDictionary(static s => s.Entity.FullName(), static s => s.SetName, StringComparer.Ordinal)));
                    entities.UnionWith(sets.Select(static s => s.Entity));
                }
            }
        }

        return new EntityTypes(contexts, entities);
    }
}
