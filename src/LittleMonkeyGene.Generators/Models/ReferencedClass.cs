namespace LittleMonkeyGene.Generators;

/// <summary>
/// A class a referenced assembly lists in its <c>LittleMonkeyGeneHooks</c> attribute, as the context's project reads
/// it: the hook or caller context class it is, or neither when the listing is stale (LMG035).
/// </summary>
/// <param name="Type">The class's name: fully qualified when it was read, as displayed when it could not be.</param>
/// <param name="Assembly">The name of the assembly that lists it.</param>
/// <param name="Hook">The hook the class is, if any.</param>
/// <param name="CallerContext">The caller context class it is, if any.</param>
internal sealed record ReferencedClass(string Type, string Assembly, HookModel? Hook, CallerContextModel? CallerContext)
{
    /// <summary>
    /// Gets a value indicating whether the context's project can register the class.
    /// </summary>
    internal bool IsAvailable => Hook is not null || CallerContext is not null;
}
