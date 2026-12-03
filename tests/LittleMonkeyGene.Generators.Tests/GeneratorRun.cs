using Microsoft.CodeAnalysis;

namespace LittleMonkeyGene.Generators.Tests;

internal sealed record GeneratorRun(
    IReadOnlyList<string> Generated,
    IReadOnlyList<string> Problems,
    GeneratorDriver Driver,
    Compilation Output)
{
    internal string Single => Generated.Should().ContainSingle().Subject;
}
