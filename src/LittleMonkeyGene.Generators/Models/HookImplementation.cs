namespace LittleMonkeyGene.Generators;

/// <summary>
/// One hook interface a class implements, with the fully qualified name of its type argument.
/// </summary>
internal sealed record HookImplementation(HookKind Kind, string Argument);
