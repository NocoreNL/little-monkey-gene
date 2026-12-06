namespace LittleMonkeyGene;

/// <summary>
/// The arguments of an operation that takes none.
/// </summary>
public sealed record NoArgs
{
    /// <summary>
    /// Gets the only value.
    /// </summary>
    public static NoArgs Value { get; } = new();
}
