using System.Text;

namespace LittleMonkeyGene.Generators;

/// <summary>
/// Writes the <c>LittleMonkeyGeneHooks</c> assembly attribute of a project without a marked context: the list of its
/// hook and caller context classes, which the generator of the context's project reads to register them.
/// </summary>
internal static class HooksAttributeEmitter
{
    /// <summary>
    /// The hint name of the generated file.
    /// </summary>
    internal const string HintName = "LittleMonkeyGeneHooks.g.cs";

    /// <summary>
    /// Writes the attribute for the listed classes.
    /// </summary>
    /// <param name="types">The fully qualified names of the classes, ordered by name.</param>
    /// <returns>The source of the generated file.</returns>
    internal static string Emit(EquatableArray<string> types)
    {
        var source = new StringBuilder();

        // Without nullable annotations: the file holds only the attribute, which has nothing to annotate.
        SourceText.AppendHeader(source, nullableAnnotations: false);
        source.Append("[assembly: ").Append(SourceText.Core).Append(".LittleMonkeyGeneHooks(");
        var first = true;
        foreach (var type in types)
        {
            source.Append(first ? "\n" : ",\n").Append("    typeof(").Append(type).Append(')');
            first = false;
        }

        source.Append(")]\n");
        return source.ToString();
    }
}
