namespace LittleMonkeyGene.Generators;

/// <summary>
/// What one class declaration contributes to the generated wiring: a hook, a caller context class, an operation, any
/// combination or none.
/// </summary>
/// <param name="Hook">The hook the class is, if any.</param>
/// <param name="CallerContext">The caller context class it is, if any.</param>
/// <param name="Operation">The operation the class is, if any.</param>
/// <param name="Listed">
/// The fully qualified name under which a project without a marked context lists the class in its
/// <c>LittleMonkeyGeneHooks</c> attribute, or <see langword="null"/> if the class is not listed.
/// </param>
internal sealed record ClassModels(HookModel? Hook, CallerContextModel? CallerContext, OperationModel? Operation, string? Listed);
