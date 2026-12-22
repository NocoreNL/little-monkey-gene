using Microsoft.CodeAnalysis;

namespace LittleMonkeyGene.Generators;

/// <summary>
/// The one walk over the types a compilation declares, which the per-compilation caches and the analyzers that look
/// at every type share.
/// </summary>
internal static class SourceTypes
{
    /// <summary>
    /// Lists every named type declared in the compilation's assembly, nested types included.
    /// </summary>
    /// <param name="compilation">The compilation.</param>
    /// <returns>The types, in the order of a depth-first walk from the global namespace.</returns>
    internal static IEnumerable<INamedTypeSymbol> All(Compilation compilation)
    {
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

                if (member is INamedTypeSymbol type)
                {
                    yield return type;
                }
            }
        }
    }
}
