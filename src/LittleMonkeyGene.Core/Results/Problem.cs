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
    IReadOnlyDictionary<string, string[]>? Details = null);
