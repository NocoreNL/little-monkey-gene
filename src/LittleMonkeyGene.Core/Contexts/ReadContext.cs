namespace LittleMonkeyGene;

/// <summary>
/// The context of one occurrence of an entity in a read, or in locating the target of a write.
/// </summary>
public sealed class ReadContext : HookContext
{
    /// <summary>
    /// Initializes a new instance of the <see cref="ReadContext"/> class. Only the library creates one.
    /// </summary>
    internal ReadContext()
    {
    }

    /// <summary>
    /// Gets the navigations from the request root to this occurrence. Empty at the root.
    /// </summary>
    public IReadOnlyList<NavigationHop> Path { get; init; } = [];

    /// <summary>
    /// Gets the operation the entities are being read for.
    /// </summary>
    public Operation Operation { get; init; } = Operation.Read;
}
