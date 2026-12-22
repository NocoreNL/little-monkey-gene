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
    internal ListedClass(INamedTypeSymbol type, string assembly)
    {
        Type = type;
        Assembly = assembly;
        IsRegistrable = ReferencedListings.IsRegistrable(type);
        Name = IsRegistrable ? type.FullName() : type.ToDisplayString();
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
}
