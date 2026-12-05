using Microsoft.CodeAnalysis;

namespace LittleMonkeyGene.Generators.Tests;

internal sealed record GeneratorRun(
    IReadOnlyList<string> Generated,
    IReadOnlyList<string> Problems,
    GeneratorDriver Driver,
    Compilation Output)
{
    internal string Single => Generated.Should().ContainSingle().Subject;

    /// <summary>
    /// Gets the trees the test supplied. The output compilation holds the generated trees after them, so the inputs
    /// are all trees but as many as were generated.
    /// </summary>
    internal IReadOnlyList<SyntaxTree> InputTrees => [.. Output.SyntaxTrees.Take(Output.SyntaxTrees.Count() - Generated.Count)];

    /// <summary>
    /// Gets the output compilation without the generated trees.
    /// </summary>
    internal Compilation Inputs => Output.RemoveSyntaxTrees(Output.SyntaxTrees.Skip(InputTrees.Count));
}
