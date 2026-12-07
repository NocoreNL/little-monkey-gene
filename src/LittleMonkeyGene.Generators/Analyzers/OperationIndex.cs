using Microsoft.CodeAnalysis;

namespace LittleMonkeyGene.Generators.Analyzers;

/// <summary>
/// What the operation analyzer compares one operation class against: the marked contexts of the compilation, their
/// entity types and sets, and every operation class the generator wires.
/// </summary>
internal sealed class OperationIndex
{
    private OperationIndex(
        List<(HashSet<string> EntityTypes, List<string> SetNames)> contexts,
        HashSet<ITypeSymbol> entities,
        List<(INamedTypeSymbol Type, OperationModel Model)> operations)
    {
        Contexts = contexts;
        Entities = entities;
        EntityNames = new HashSet<string>(contexts.SelectMany(static c => c.EntityTypes), StringComparer.Ordinal);
        Operations = operations;
    }

    /// <summary>
    /// Gets the marked contexts that get generated code: the fully qualified names of their entity types, and their
    /// set names.
    /// </summary>
    internal List<(HashSet<string> EntityTypes, List<string> SetNames)> Contexts { get; }

    /// <summary>
    /// Gets the entity types of every marked context.
    /// </summary>
    internal HashSet<ITypeSymbol> Entities { get; }

    /// <summary>
    /// Gets the fully qualified names of the entity types of every marked context.
    /// </summary>
    internal HashSet<string> EntityNames { get; }

    /// <summary>
    /// Gets the operation classes the generator wires, with what it reads from them.
    /// </summary>
    internal List<(INamedTypeSymbol Type, OperationModel Model)> Operations { get; }

    /// <summary>
    /// Builds the index from the types declared in a compilation.
    /// </summary>
    internal static OperationIndex Build(Compilation compilation)
    {
        var contexts = new List<(HashSet<string> EntityTypes, List<string> SetNames)>();
        var entities = new HashSet<ITypeSymbol>(SymbolEqualityComparer.Default);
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

                if (member is not INamedTypeSymbol type)
                {
                    continue;
                }

                if (type.GetAttributes().Any(static a => a.AttributeClass?.ToDisplayString() == KnownNames.ApiContextAttribute)
                    && ModelReader.GetsGeneratedCode(type))
                {
                    var sets = type.EntitySets().ToList();
                    contexts.Add((
                        new HashSet<string>(sets.Select(static s => s.Entity.FullName()), StringComparer.Ordinal),
                        sets.Select(static s => s.SetName).ToList()));
                    entities.UnionWith(sets.Select(static s => s.Entity));
                }

                if (type.OperationInterfaces().Any() && OperationReader.Read(type) is { } model)
                {
                    operations.Add((type, model));
                }
            }
        }

        return new OperationIndex(contexts, entities, operations);
    }

    /// <summary>
    /// Tells whether a type is an entity type of a marked context, or a class derived from one.
    /// </summary>
    internal bool IsEntityLike(ITypeSymbol type)
    {
        for (var current = type; current is not null; current = current.BaseType)
        {
            if (Entities.Contains(current))
            {
                return true;
            }
        }

        return false;
    }
}
