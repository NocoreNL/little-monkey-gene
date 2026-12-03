namespace LittleMonkeyGene;

/// <summary>
/// The context of a write to one entity.
/// </summary>
/// <typeparam name="T">The entity type being written.</typeparam>
public sealed class WriteContext<T> : HookContext
    where T : class
{
    /// <summary>
    /// Gets the write that is being performed.
    /// </summary>
    public required Operation Operation { get; init; }
}
