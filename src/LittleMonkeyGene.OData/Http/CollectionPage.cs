namespace LittleMonkeyGene;

/// <summary>
/// The sequence a flat and an expanded read of a collection share: the window, the page size, the count when asked
/// for, the page's rows and the cut to the page. Each caller keeps its own queries and the type of its rows.
/// </summary>
internal static class CollectionPage
{
    /// <summary>
    /// Reads a page of a collection. A failure of the count or of the rows is written as its problem, and the answer
    /// is <see langword="null"/>.
    /// </summary>
    /// <typeparam name="T">The entity type of the collection.</typeparam>
    /// <typeparam name="TRow">The type of a row the caller reads.</typeparam>
    /// <param name="request">The request.</param>
    /// <param name="filtered">The collection with its <c>$filter</c>, for the count.</param>
    /// <param name="ordered">The collection with its <c>$filter</c> and <c>$orderby</c>, for the page.</param>
    /// <param name="list">Lists the rows of the page query, as the caller reads them.</param>
    /// <param name="countOnly">Whether only the count is wanted: it is read, and no rows are.</param>
    /// <returns>The page, or <see langword="null"/> when a problem has been written. When <paramref name="countOnly"/> is set or the window asks for <c>$count</c>, a page's <c>Count</c> is set.</returns>
    internal static async Task<CollectionRows<TRow>?> ReadAsync<T, TRow>(
        ODataRequest request,
        ApiQuery<T> filtered,
        ApiQuery<T> ordered,
        Func<ApiQuery<T>, CancellationToken, Task<ApiResult<IReadOnlyList<TRow>>>> list,
        bool countOnly = false)
        where T : class
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(filtered);
        ArgumentNullException.ThrowIfNull(ordered);
        ArgumentNullException.ThrowIfNull(list);
        var window = ODataWindow.From(request);
        var size = window.PageSize(request.Options.PageSize);
        long? count = null;
        if (countOnly || window.Count)
        {
            count = await ReadHandler.CountAsync(request, filtered).ConfigureAwait(false);
            if (count is null)
            {
                return null;
            }
        }

        if (countOnly)
        {
            return new CollectionRows<TRow>([], null, count, window, size);
        }

        var result = await list(window.Page(ordered, size), request.Http.RequestAborted).ConfigureAwait(false);
        if (result.Problem is { } problem)
        {
            await ODataErrors.WriteProblemAsync(request.Http, problem).ConfigureAwait(false);
            return null;
        }

        var (rows, next) = window.Cut(result.Value, size, request.Http.Request);
        return new CollectionRows<TRow>(rows, next, count, window, size);
    }
}
