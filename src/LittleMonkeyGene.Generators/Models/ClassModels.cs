namespace LittleMonkeyGene.Generators;

/// <summary>
/// What one class declaration contributes to the generated wiring: a hook, a caller context class, both or neither.
/// </summary>
/// <param name="Hook">The hook the class is, if any.</param>
/// <param name="CallerContext">The caller context class it is, if any.</param>
internal sealed record ClassModels(HookModel? Hook, CallerContextModel? CallerContext);
