namespace LittleMonkeyGene;

/// <summary>
/// The result of an action that returns nothing.
/// </summary>
public sealed record NoResult
{
    /// <summary>
    /// Gets the only value.
    /// </summary>
    public static NoResult Value { get; } = new();
}
