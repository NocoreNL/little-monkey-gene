namespace LittleMonkeyGene.Generators;

/// <summary>
/// One hook interface a class implements, with the fully qualified name of its type argument.
/// </summary>
/// <param name="Kind">The hook interface.</param>
/// <param name="Argument">The fully qualified name of the interface's type argument.</param>
/// <param name="ArgumentBaseClasses">The fully qualified names of the base classes of the type argument.</param>
internal sealed record HookImplementation(HookKind Kind, string Argument, EquatableArray<string> ArgumentBaseClasses);
