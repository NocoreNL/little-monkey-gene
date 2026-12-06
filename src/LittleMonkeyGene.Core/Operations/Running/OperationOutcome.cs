namespace LittleMonkeyGene;

/// <summary>
/// What an operation returned, materialised: an entity re-read through the filters (or <see langword="null"/> when
/// they hide it), a list of re-read entities as an <see cref="IReadOnlyList{T}"/> of the entity type, a value as it
/// is, or <see cref="NoResult.Value"/>.
/// </summary>
/// <param name="Value">The result.</param>
/// <param name="Token">The concurrency token of the bound target after an action, when its type has one.</param>
internal sealed record OperationOutcome(object? Value, ConcurrencyToken? Token = null);
