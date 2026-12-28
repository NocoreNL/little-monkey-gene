using System.Collections.Immutable;
using Microsoft.CodeAnalysis;

namespace LittleMonkeyGene.Generators;

/// <summary>
/// A class a referenced assembly lists in its <c>LittleMonkeyGeneHooks</c> attribute, as the symbol the context's
/// project resolves it to. Held only by the per-compilation <see cref="ReferencedClasses"/>; the generator projects it
/// to a <see cref="ReferencedClass"/> before it becomes a pipeline value.
/// </summary>
internal sealed class ListedClass
{
    /// <summary>
    /// Initializes a new instance of the <see cref="ListedClass"/> class.
    /// </summary>
    /// <param name="type">The listed type, as the context's project resolves it.</param>
    /// <param name="assembly">The name of the assembly that lists it.</param>
    /// <param name="compilation">The compilation of the context's project.</param>
    internal ListedClass(INamedTypeSymbol type, string assembly, Compilation compilation)
    {
        Type = type;
        Assembly = assembly;
        IsRegistrable = ReferencedListings.IsRegistrable(type);
        Name = IsRegistrable ? type.FullName() : type.ToDisplayString();
        Foreign = IsRegistrable ? ForeignTypes(type, compilation) : [];
        ForeignContexts = IsRegistrable ? [.. type.ForContexts().Where(t => !t.IsNamedAsItselfIn(compilation)).Distinct<ITypeSymbol>(SymbolEqualityComparer.Default)] : [];
    }

    /// <summary>
    /// Gets the listed type.
    /// </summary>
    internal INamedTypeSymbol Type { get; }

    /// <summary>
    /// Gets the name of the assembly that lists the type.
    /// </summary>
    internal string Assembly { get; }

    /// <summary>
    /// Gets a value indicating whether the context's project can register the type; a listing that cannot is stale
    /// (LMG035).
    /// </summary>
    internal bool IsRegistrable { get; }

    /// <summary>
    /// Gets the type's name: fully qualified, with <c>global::</c>, when it can be registered, and as displayed when it
    /// cannot, as LMG035 names it.
    /// </summary>
    internal string Name { get; }

    /// <summary>
    /// Gets the types the class's registrations name (its hook interfaces' type arguments and their base classes, the
    /// types it declares a scope for, and its caller context value types) that the context's project names as another
    /// type, as when the listing assembly compiles a linked copy of a source file of the context's project. Nothing is
    /// registered for them (LMG039): generated code that named them would name the other type and fail to compile.
    /// Ordered by name.
    /// </summary>
    internal ImmutableArray<ITypeSymbol> Foreign { get; }

    /// <summary>
    /// Gets the contexts the class names with <c>IForContext&lt;TContext&gt;</c> that the context's project names as
    /// another type. The class is limited to them by identity, so it applies to no context of the project
    /// (<see cref="ModelReader.Contexts"/>).
    /// </summary>
    internal ImmutableArray<ITypeSymbol> ForeignContexts { get; }

    /// <summary>
    /// Reads the class as a hook, without what it declares for a <see cref="Foreign"/> type, and with a
    /// <see cref="ForeignContexts"/> context as one the project does not have.
    /// </summary>
    internal HookModel? ReadHook() => ModelReader.ReadHook(Type, IsKept, IsOwnContext);

    /// <summary>
    /// Reads the class as a caller context class, without a <see cref="Foreign"/> value type, and with a
    /// <see cref="ForeignContexts"/> context as one the project does not have.
    /// </summary>
    internal CallerContextModel? ReadCallerContext() => ModelReader.ReadCallerContext(Type, IsKept, IsOwnContext);

    private static ImmutableArray<ITypeSymbol> ForeignTypes(INamedTypeSymbol type, Compilation compilation)
        => [
            .. type.HookInterfaces()
                .SelectMany(static h => h.Argument.BaseClasses().Cast<ITypeSymbol>().Prepend(h.Argument))
                .Concat(type.ScopedFor())
                .Concat(type.CallerContextValues())
                .Distinct<ITypeSymbol>(SymbolEqualityComparer.Default)
                .Where(t => !t.IsNamedAsItselfIn(compilation))
                .OrderBy(static t => t.ToDisplayString(), StringComparer.Ordinal),
        ];

    private bool IsKept(ITypeSymbol type) => !Foreign.Contains(type, SymbolEqualityComparer.Default);

    private bool IsOwnContext(ITypeSymbol context) => !ForeignContexts.Contains(context, SymbolEqualityComparer.Default);
}
