using Microsoft.CodeAnalysis;

namespace LittleMonkeyGene.Generators.Analyzers;

/// <summary>
/// What the operation analyzer compares one operation class against: the entity types of the compilation, and every
/// operation class the generator wires.
/// </summary>
internal sealed class OperationIndex
{
    private OperationIndex(EntityHierarchy entities, List<(INamedTypeSymbol Type, OperationModel Model)> operations)
    {
        Entities = entities;
        Operations = operations;
        Methods = entities.Contexts
            .Select(c => operations
                .Where(o => OperationEmitter.BelongsTo(o.Model, c.Context, c.EntityTypes, entities.EntityNames))
                .Select(o => (o.Type, o.Model, OperationEmitter.Method(o.Model, c.Exposed)))
                .ToList())
            .ToList();
    }

    /// <summary>
    /// Gets the marked contexts and their entity types.
    /// </summary>
    internal EntityHierarchy Entities { get; }

    /// <summary>
    /// Gets the operation classes the generator wires, with what it reads from them.
    /// </summary>
    internal List<(INamedTypeSymbol Type, OperationModel Model)> Operations { get; }

    /// <summary>
    /// Gets, for each marked context in the order of <see cref="EntityHierarchy.Contexts"/>, the operation classes the
    /// context gets, with the typed in-process method the generator would write for each.
    /// </summary>
    internal List<List<(INamedTypeSymbol Type, OperationModel Model, TypedMethod Method)>> Methods { get; }

    /// <summary>
    /// Builds the index from the types declared in a compilation.
    /// </summary>
    internal static OperationIndex Build(Compilation compilation)
    {
        var operations = new List<(INamedTypeSymbol Type, OperationModel Model)>();
        foreach (var type in SourceTypes.All(compilation))
        {
            if (type.OperationInterfaces().Any() && OperationReader.Read(type, compilation) is { } model)
            {
                operations.Add((type, model));
            }
        }

        return new OperationIndex(EntityHierarchy.For(compilation), operations);
    }

    /// <summary>
    /// Returns the marked contexts that get an operation class, as <see cref="OperationEmitter.BelongsTo"/> decides it.
    /// </summary>
    /// <param name="type">The operation class.</param>
    /// <returns>The contexts, in the order of <see cref="EntityHierarchy.Contexts"/>.</returns>
    internal IEnumerable<ContextEntities> ContextsOf(INamedTypeSymbol type)
        => Entities.Contexts.Where((_, i) => Methods[i].Any(m => SymbolEqualityComparer.Default.Equals(m.Type, type)));

    /// <summary>
    /// Tells whether some marked context gets both of two operation classes, so that they can collide there.
    /// </summary>
    /// <param name="type">One operation class.</param>
    /// <param name="other">The other operation class.</param>
    /// <returns>Whether a context gets both.</returns>
    internal bool ShareAContext(INamedTypeSymbol type, INamedTypeSymbol other)
        => Methods.Any(methods => methods.Any(m => SymbolEqualityComparer.Default.Equals(m.Type, type))
            && methods.Any(m => SymbolEqualityComparer.Default.Equals(m.Type, other)));
}
