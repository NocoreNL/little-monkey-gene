namespace LittleMonkeyGene;

/// <summary>
/// What an operation returned, materialised: an entity re-read through the filters (or <see langword="null"/> when
/// they hide it), a list of re-read entities as an <see cref="IReadOnlyList{T}"/> of the entity type, a value as it
/// is, or <see cref="NoResult.Value"/>. With a <see cref="OperationCall.Selection"/> the entities are read projected by
/// it.
/// </summary>
/// <param name="Value">The result.</param>
/// <param name="Token">The concurrency token of the bound target after an action, when its type has one.</param>
/// <param name="SelectionProblem">
/// For an action with a <see cref="OperationCall.Selection"/>: the problem of the selected read after the commit, such
/// as a denied read of a type the selection reaches. <see cref="Value"/> then holds the entities read without the
/// selection, as a call without one gets them. <see langword="null"/> otherwise.
/// </param>
internal sealed record OperationOutcome(object? Value, ConcurrencyToken? Token = null, Problem? SelectionProblem = null);
