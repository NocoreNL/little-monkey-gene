namespace LittleMonkeyGene;

/// <summary>
/// The untyped outcome of an action: the value it returned, or the problem that stopped it.
/// </summary>
/// <param name="Problem">The problem, or <see langword="null"/> on success.</param>
/// <param name="Value">The value on success.</param>
internal sealed record ActionOutcome(Problem? Problem, object? Value);
