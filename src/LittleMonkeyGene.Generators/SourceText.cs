using Microsoft.CodeAnalysis.CSharp;

namespace LittleMonkeyGene.Generators;

/// <summary>
/// Helpers for writing generated C#, shared by the emitters of the generator.
/// </summary>
internal static class SourceText
{
    /// <summary>
    /// The global-qualified namespace of the core library.
    /// </summary>
    internal const string Core = "global::LittleMonkeyGene";

    /// <summary>
    /// The global-qualified name of <c>IServiceCollection</c>.
    /// </summary>
    internal const string Services = "global::Microsoft.Extensions.DependencyInjection.IServiceCollection";

    /// <summary>
    /// The global-qualified name of the class that holds <c>TryAdd</c> for a service collection.
    /// </summary>
    internal const string TryAdd = "global::Microsoft.Extensions.DependencyInjection.Extensions.ServiceCollectionDescriptorExtensions";

    /// <summary>
    /// Writes a type for an XML doc comment: a cref for a plain named type, escaped text for a generic, array,
    /// pointer or tuple type, which a cref cannot always express.
    /// </summary>
    internal static string TypeReference(string type)
        => type.IndexOfAny(['<', '>', '[', ']', '(', ')', '*', '?']) < 0
            ? "<see cref=\"" + type + "\"/>"
            : "<c>" + System.Security.SecurityElement.Escape(type) + "</c>";

    /// <summary>
    /// Writes a global-qualified type name as a person reads it, without any <c>global::</c> qualifier, also those
    /// inside type arguments: <c>Shop.Filter&lt;Shop.Supplier&gt;</c>.
    /// </summary>
    internal static string WithoutGlobal(string type)
        => type.Replace("global::", string.Empty);

    /// <summary>
    /// Escapes a member name that is a C# keyword.
    /// </summary>
    internal static string Identifier(string name)
        => SyntaxFacts.GetKeywordKind(name) == SyntaxKind.None ? name : "@" + name;

    /// <summary>
    /// Returns the name of the class the generator writes for a marked context.
    /// </summary>
    /// <param name="baseName">The name generated classes and methods of the context start with (<c>GeneratedBaseName</c>).</param>
    internal static string ApiClassName(string baseName)
        => baseName + "Api";

    /// <summary>
    /// Returns the name of the method, in <see cref="ApiClassName"/>, that registers the API of a marked context.
    /// </summary>
    /// <param name="baseName">The name generated classes and methods of the context start with (<c>GeneratedBaseName</c>).</param>
    internal static string ApiMethodName(string baseName)
        => "Add" + baseName + "Api";

    /// <summary>
    /// Returns the fully qualified name of the method that registers the API of a marked context, for generated code
    /// that calls it: <c>global::Shop.ShopContextApi.AddShopContextApi</c>.
    /// </summary>
    /// <param name="contextNamespace">The namespace of the context, or <see langword="null"/> for the global namespace.</param>
    /// <param name="baseName">The name generated classes and methods of the context start with (<c>GeneratedBaseName</c>).</param>
    internal static string ApiRegistration(string? contextNamespace, string baseName)
        => "global::" + (contextNamespace is null ? string.Empty : contextNamespace + ".") + ApiClassName(baseName) + "." + ApiMethodName(baseName);
}
