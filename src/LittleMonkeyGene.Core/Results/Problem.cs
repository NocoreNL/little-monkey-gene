namespace LittleMonkeyGene;

/// <summary>
/// Describes why a request was stopped. Each protocol adapter maps it to its own error format.
/// </summary>
/// <param name="Kind">The classification of the problem.</param>
/// <param name="Message">A message that is safe to show to the caller.</param>
/// <param name="Details">Optional messages per property name.</param>
public sealed record Problem(
    ProblemKind Kind,
    string Message,
    IReadOnlyDictionary<string, string[]>? Details = null)
{
    /// <summary>
    /// Gets a value indicating whether the problem refuses an argument of the adapter's request rather than the data,
    /// such as a cursor given to a query that orders its rows itself; an adapter answers it as a bad argument.
    /// </summary>
    internal bool IsBadArgument { get; init; }
}
