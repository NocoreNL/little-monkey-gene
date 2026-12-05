namespace LittleMonkeyGene;

/// <summary>
/// The precondition a write's <c>If-Match</c> header sets: none, any current version (<c>*</c>), or the version a
/// concurrency token names.
/// </summary>
/// <param name="Token">
/// The concurrency token the row must still have, or <see langword="null"/> when the header is left out or is <c>*</c>.
/// </param>
/// <param name="AnyVersion">Whether the header is <c>*</c>, which only asks that the row exist.</param>
internal readonly record struct IfMatch(ConcurrencyToken? Token, bool AnyVersion)
{
    /// <summary>
    /// Gives the problem a write answers. With <c>If-Match: *</c>, any <see cref="ProblemKind.NotFound"/> becomes
    /// <see cref="ProblemKind.PreconditionFailed"/> with the same message, because <c>*</c> requires the target to exist
    /// (RFC 9110 §13.1.1: <c>*</c> is false when the target has no current representation): the core's missing or
    /// hidden row alike, and also a <see cref="ProblemKind.NotFound"/> a hook returns. With a specific tag, or none, it
    /// stays <see cref="ProblemKind.NotFound"/>.
    /// </summary>
    /// <param name="problem">The problem that stopped the write.</param>
    /// <returns>The problem to answer.</returns>
    internal Problem Answer(Problem problem)
    {
        ArgumentNullException.ThrowIfNull(problem);
        return AnyVersion && problem.Kind == ProblemKind.NotFound ? problem with { Kind = ProblemKind.PreconditionFailed } : problem;
    }
}
