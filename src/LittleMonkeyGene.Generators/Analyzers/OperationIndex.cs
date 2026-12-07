using Microsoft.CodeAnalysis;

namespace LittleMonkeyGene.Generators.Analyzers;

/// <summary>
/// What the operation analyzer compares one operation class against: the entity types of the compilation, and every
/// operation class the generator wires.
/// </summary>
internal sealed class OperationIndex
{
    private OperationIndex(EntityTypes entities, List<(INamedTypeSymbol Type, OperationModel Model)> operations)
    {
        Entities = entities;
        Operations = operations;
        Methods = entities.Contexts
            .Select(c => operations
                .Where(o => OperationEmitter.BelongsTo(o.Model, c.EntityTypes, entities.EntityNames))
                .Select(o => (o.Type, o.Model, OperationEmitter.Method(o.Model, c.Exposed)))
                .ToList())
            .ToList();
    }

    /// <summary>
    /// Gets the marked contexts and their entity types.
    /// </summary>
    internal EntityTypes Entities { get; }

    /// <summary>
    /// Gets the operation classes the generator wires, with what it reads from them.
    /// </summary>
    internal List<(INamedTypeSymbol Type, OperationModel Model)> Operations { get; }

    /// <summary>
    /// Gets, for each marked context in the order of <see cref="EntityTypes.Contexts"/>, the operation classes the
    /// context gets, with the typed in-process method the generator would write for each.
    /// </summary>
    internal List<List<(INamedTypeSymbol Type, OperationModel Model, TypedMethod Method)>> Methods { get; }

    /// <summary>
    /// Builds the index from the types declared in a compilation.
    /// </summary>
    internal static OperationIndex Build(Compilation compilation)
    {
        var operations = new List<(INamedTypeSymbol Type, OperationModel Model)>();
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

                if (member is INamedTypeSymbol type && type.OperationInterfaces().Any() && OperationReader.Read(type, compilation) is { } model)
                {
                    operations.Add((type, model));
                }
            }
        }

        return new OperationIndex(EntityTypes.For(compilation), operations);
    }
}
