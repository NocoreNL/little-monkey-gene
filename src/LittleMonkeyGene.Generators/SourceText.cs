using Microsoft.CodeAnalysis.CSharp;

namespace LittleMonkeyGene.Generators;

/// <summary>
/// Helpers for writing generated C#, shared by the generators.
/// </summary>
internal static class SourceText
{
    /// <summary>
    /// Writes a type for an XML doc comment: a cref for a plain named type, escaped text for a generic, array,
    /// pointer or tuple type, which a cref cannot always express.
    /// </summary>
    internal static string TypeReference(string type)
        => type.IndexOfAny(['<', '>', '[', ']', '(', ')', '*', '?']) < 0
            ? "<see cref=\"" + type + "\"/>"
            : "<c>" + System.Security.SecurityElement.Escape(type) + "</c>";

    /// <summary>
    /// Escapes a member name that is a C# keyword.
    /// </summary>
    internal static string Identifier(string name)
        => SyntaxFacts.GetKeywordKind(name) == SyntaxKind.None ? name : "@" + name;
}
