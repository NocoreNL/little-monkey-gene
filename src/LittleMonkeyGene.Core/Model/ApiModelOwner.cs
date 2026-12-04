namespace LittleMonkeyGene;

/// <summary>
/// Marks which context the registered <see cref="ApiModel"/> was built for, so that a second marked context is
/// refused instead of silently sharing it.
/// </summary>
/// <param name="ContextType">The database context the registered model belongs to.</param>
internal sealed record ApiModelOwner(Type ContextType);
