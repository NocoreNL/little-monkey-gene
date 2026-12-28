using Microsoft.CodeAnalysis;

namespace LittleMonkeyGene.Generators;

/// <summary>
/// The entity data of one marked context that gets generated code, as <see cref="EntityHierarchy"/> reads it, so that
/// a rule can test or group by context.
/// </summary>
internal sealed class ContextEntities
{
    /// <summary>
    /// Initializes a new instance of the <see cref="ContextEntities"/> class.
    /// </summary>
    /// <param name="context">The fully qualified name of the context, with <c>global::</c>.</param>
    /// <param name="name">The simple name of the context.</param>
    /// <param name="entityTypes">The fully qualified names of the context's entity types.</param>
    /// <param name="setNames">The names of the context's sets.</param>
    /// <param name="exposed">The set each exposed entity type is exposed through.</param>
    /// <param name="entities">The context's entity types.</param>
    /// <param name="baseTypes">The base classes (other than <see cref="object"/>) and interfaces of the entity types.</param>
    internal ContextEntities(
        string context,
        string name,
        HashSet<string> entityTypes,
        List<string> setNames,
        Dictionary<string, string> exposed,
        HashSet<ITypeSymbol> entities,
        HashSet<ITypeSymbol> baseTypes)
    {
        Context = context;
        Name = name;
        EntityTypes = entityTypes;
        SetNames = setNames;
        Exposed = exposed;
        Entities = entities;
        BaseTypes = baseTypes;
    }

    /// <summary>
    /// Gets the fully qualified name of the context, with <c>global::</c>, as <see cref="ContextLimits.Applies"/> takes
    /// it.
    /// </summary>
    internal string Context { get; }

    /// <summary>
    /// Gets the simple name of the context, for messages.
    /// </summary>
    internal string Name { get; }

    /// <summary>
    /// Gets the fully qualified names of the context's entity types.
    /// </summary>
    internal HashSet<string> EntityTypes { get; }

    /// <summary>
    /// Gets the names of the context's sets.
    /// </summary>
    internal List<string> SetNames { get; }

    /// <summary>
    /// Gets the set each exposed entity type is exposed through (the first set that names it, as the generator reads it).
    /// </summary>
    internal Dictionary<string, string> Exposed { get; }

    /// <summary>
    /// Gets the context's entity types.
    /// </summary>
    internal HashSet<ITypeSymbol> Entities { get; }

    /// <summary>
    /// Gets the base classes (other than <see cref="object"/>) and interfaces of the context's entity types.
    /// </summary>
    internal HashSet<ITypeSymbol> BaseTypes { get; }

    /// <summary>
    /// Tells whether a type can hold an entity of this context: one of its entity types, a class derived from one, or a
    /// base class (other than <see cref="object"/>) or interface of one.
    /// </summary>
    /// <param name="type">The type.</param>
    /// <returns>Whether the type can hold an entity of the context.</returns>
    internal bool IsEntityLike(ITypeSymbol type)
        => EntityHierarchy.IsEntityLike(type, Entities, BaseTypes);
}
