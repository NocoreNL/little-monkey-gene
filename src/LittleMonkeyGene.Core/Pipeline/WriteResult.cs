namespace LittleMonkeyGene;

/// <summary>
/// The outcome of a write.
/// </summary>
/// <param name="Problem">Why the write was stopped, or <see langword="null"/> when it committed.</param>
/// <param name="Item">The written entity, with database-generated values; <see langword="null"/> when the write was stopped.</param>
/// <param name="Token">
/// The values of the entity's concurrency tokens after the commit; <see langword="null"/> when the write was stopped or
/// the entity type has no tokens.
/// </param>
internal sealed record WriteResult(Problem? Problem, object? Item, ConcurrencyToken? Token = null)
{
    /// <summary>
    /// Gives the outcome of an insert as the in-process API answers it.
    /// </summary>
    /// <typeparam name="T">The entity type.</typeparam>
    /// <returns>The inserted item, or the problem.</returns>
    internal ApiResult<T> ToItem<T>()
        => Problem is { } problem ? ApiResult<T>.Failure(problem) : ApiResult<T>.Success((T)Item!);

    /// <summary>
    /// Gives the outcome of an update or replace as the in-process API answers it.
    /// </summary>
    /// <typeparam name="T">The entity type.</typeparam>
    /// <returns>The written item with its token, or the problem.</returns>
    internal ApiResult<Versioned<T>> ToVersioned<T>()
        => Problem is { } problem
            ? ApiResult<Versioned<T>>.Failure(problem)
            : ApiResult<Versioned<T>>.Success(new Versioned<T>((T)Item!, Token));

    /// <summary>
    /// Gives the outcome of a delete as the in-process API answers it.
    /// </summary>
    /// <returns>A success, or the problem.</returns>
    internal ApiResult ToDeleted() => Problem is { } problem ? ApiResult.Failure(problem) : ApiResult.Success();
}
