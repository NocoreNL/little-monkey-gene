namespace LittleMonkeyGene;

/// <summary>
/// The remainder of a wrapped write: the next wrapper, or the staging of the change itself.
/// </summary>
/// <returns>The outcome of the remainder.</returns>
public delegate ValueTask<HookResult> WriteStep();
