namespace LittleMonkeyGene;

/// <summary>
/// Runs the terminal call of a read, with each row's concurrency token when the set has one, so that every entity
/// the adapter writes out can carry its ETag.
/// </summary>
internal static class ODataRows
{
    /// <summary>
    /// Runs a query as one operation and returns its rows.
    /// </summary>
    /// <typeparam name="T">The entity type the query yields.</typeparam>
    /// <param name="query">The query, which may be shaped with <c>Select</c> or <c>SelectMany</c>.</param>
    /// <param name="versioned">
    /// Whether to read each row's concurrency token; only for an entity type that has one, as
    /// <see cref="ODataSchema.HasConcurrency"/> tells.
    /// </param>
    /// <param name="ct">Signals cancellation of the operation.</param>
    /// <returns>The rows, each with its token, or <see langword="null"/> tokens when not versioned; or the problem that stopped the operation.</returns>
    internal static async Task<ApiResult<IReadOnlyList<Versioned<T>>>> ListAsync<T>(ApiQuery<T> query, bool versioned, CancellationToken ct)
        where T : class
    {
        ArgumentNullException.ThrowIfNull(query);
        if (versioned)
        {
            return await query.WithConcurrencyTokens().ToListAsync(ct).ConfigureAwait(false);
        }

        var result = await query.ToListAsync(ct).ConfigureAwait(false);
        return result.Problem is { } problem
            ? ApiResult<IReadOnlyList<Versioned<T>>>.Failure(problem)
            : ApiResult<IReadOnlyList<Versioned<T>>>.Success([.. result.Value.Select(item => new Versioned<T>(item, null))]);
    }

    /// <summary>
    /// Runs a query as one operation and returns its first row.
    /// </summary>
    /// <typeparam name="T">The entity type the query yields.</typeparam>
    /// <param name="query">The query, which may be shaped with <c>Select</c>.</param>
    /// <param name="versioned">
    /// Whether to read the row's concurrency token; only for an entity type that has one, as
    /// <see cref="ODataSchema.HasConcurrency"/> tells.
    /// </param>
    /// <param name="ct">Signals cancellation of the operation.</param>
    /// <returns>The first row, or <see langword="null"/> when there is none; or the problem that stopped the operation.</returns>
    internal static async Task<ApiResult<Versioned<T>?>> FirstOrDefaultAsync<T>(ApiQuery<T> query, bool versioned, CancellationToken ct)
        where T : class
    {
        ArgumentNullException.ThrowIfNull(query);
        if (versioned)
        {
            return await query.WithConcurrencyTokens().FirstOrDefaultAsync(ct).ConfigureAwait(false);
        }

        var result = await query.FirstOrDefaultAsync(ct).ConfigureAwait(false);
        return result.Problem is { } problem
            ? ApiResult<Versioned<T>?>.Failure(problem)
            : ApiResult<Versioned<T>?>.Success(result.Value is { } item ? new Versioned<T>(item, null) : null);
    }
}
