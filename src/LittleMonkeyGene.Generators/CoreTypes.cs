using Microsoft.CodeAnalysis;

namespace LittleMonkeyGene.Generators;

/// <summary>
/// Recognises the core library's types, marked contexts and EF Core's <c>DbSet</c> by name. The generator does not
/// reference the core library, and <c>GetTypeByMetadataName</c> returns <see langword="null"/> when two assemblies
/// define a name, which would silently switch every check off; a name never does.
/// </summary>
internal static class CoreTypes
{
    /// <summary>
    /// Tells whether a type is a core library type of the given name: a named type, by the name of its original
    /// definition, in the namespace <c>LittleMonkeyGene</c> directly under the global namespace.
    /// </summary>
    /// <param name="type">The type, or <see langword="null"/>.</param>
    /// <param name="name">The simple name, without arity: <c>ApiCaller</c>.</param>
    /// <returns>Whether the type is the core type.</returns>
    internal static bool IsCore(ITypeSymbol? type, string name)
        => type is INamedTypeSymbol named
            && named.OriginalDefinition.Name == name
            && IsCoreNamespace(named.ContainingNamespace);

    /// <summary>
    /// Tells whether a namespace is the core library's: <c>LittleMonkeyGene</c> directly under the global namespace,
    /// not one below it such as <c>LittleMonkeyGene.Samples</c>.
    /// </summary>
    /// <param name="ns">The namespace, or <see langword="null"/>.</param>
    /// <returns>Whether it is the core namespace.</returns>
    internal static bool IsCoreNamespace(INamespaceSymbol? ns)
        => ns is { Name: KnownNames.Namespace, ContainingNamespace.IsGlobalNamespace: true };

    /// <summary>
    /// Tells whether a symbol carries a core library attribute.
    /// </summary>
    /// <param name="symbol">The symbol.</param>
    /// <param name="metadataName">The simple name of the attribute class: <c>OptionalCallerContextAttribute</c>.</param>
    /// <returns>Whether the attribute is applied.</returns>
    internal static bool HasCoreAttribute(ISymbol symbol, string metadataName)
        => symbol.GetAttributes().Any(a => IsCore(a.AttributeClass, metadataName));

    /// <summary>
    /// Tells whether a type is marked <c>[ApiContext]</c>, whether or not the generator writes code for it.
    /// </summary>
    /// <param name="type">The type.</param>
    /// <returns>Whether the type is marked.</returns>
    internal static bool IsApiContext(INamedTypeSymbol type)
        => type.GetAttributes().Any(static a => a.AttributeClass?.ToDisplayString() == KnownNames.ApiContextAttribute);

    /// <summary>
    /// Tells whether a type is EF Core's <c>DbSet&lt;T&gt;</c> itself; a class derived from it is not.
    /// </summary>
    /// <param name="type">The type, or <see langword="null"/>.</param>
    /// <returns>Whether the type is <c>DbSet&lt;T&gt;</c>.</returns>
    internal static bool IsDbSet(ITypeSymbol? type)
        => type is INamedTypeSymbol { Name: "DbSet", TypeArguments.Length: 1 } set
            && set.ContainingNamespace.ToDisplayString() == KnownNames.EntityFrameworkCoreNamespace;
}
