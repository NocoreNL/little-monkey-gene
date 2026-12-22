namespace LittleMonkeyGene.Generators;

/// <summary>
/// A class a referenced assembly lists in its <c>LittleMonkeyGeneHooks</c> attribute that the context's project can
/// register, as the generator wires it: the hook or caller context class it is, or both. A stale listing (LMG035) is
/// left to <c>HookClassAnalyzer</c> and has no model.
/// </summary>
/// <param name="Type">The class's fully qualified name.</param>
/// <param name="Assembly">The name of the assembly that lists it.</param>
/// <param name="Hook">The hook the class is, if any.</param>
/// <param name="CallerContext">The caller context class it is, if any.</param>
internal sealed record ReferencedClass(string Type, string Assembly, HookModel? Hook, CallerContextModel? CallerContext);
