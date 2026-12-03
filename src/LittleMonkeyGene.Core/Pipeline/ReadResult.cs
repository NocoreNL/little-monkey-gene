namespace LittleMonkeyGene;

/// <summary>
/// The outcome of a read.
/// </summary>
/// <param name="Problem">Why the read was stopped, or <see langword="null"/> when it succeeded.</param>
/// <param name="Items">The entities read; empty when the read was stopped.</param>
public sealed record ReadResult(Problem? Problem, IReadOnlyList<object> Items);
