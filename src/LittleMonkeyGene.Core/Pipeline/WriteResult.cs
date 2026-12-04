namespace LittleMonkeyGene;

/// <summary>
/// The outcome of a write.
/// </summary>
/// <param name="Problem">Why the write was stopped, or <see langword="null"/> when it committed.</param>
/// <param name="Item">The written entity, with database-generated values; <see langword="null"/> when the write was stopped.</param>
internal sealed record WriteResult(Problem? Problem, object? Item);
