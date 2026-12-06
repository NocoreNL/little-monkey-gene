using Microsoft.EntityFrameworkCore;

namespace LittleMonkeyGene;

/// <summary>
/// Reads what a path addresses with its <c>$expand</c>: the query, with its filters, ordering and paging applied as a
/// read without <c>$expand</c> applies them, is projected through Core's guarded projection, which reads every
/// expanded navigation in the same operation with the filters of each expanded type at its place, and the concurrency
/// tokens of every versioned level. The result goes to <see cref="ResourceWriter"/>.
/// </summary>
internal static class ExpandReader
{
    /// <summary>
    /// Writes a collection with its expansions: a page of entities with <c>@odata.count</c> when asked for and a next
    /// link when more remain, counted and paged by the same rules as a read without <c>$expand</c>
    /// (<see cref="ReadHandler.CountAsync"/>, <see cref="ODataWindow.Page"/> and <see cref="ODataWindow.Cut"/>).
    /// </summary>
    /// <typeparam name="TContext">The database context whose entities the API exposes.</typeparam>
    /// <typeparam name="T">The entity type of the collection.</typeparam>
    /// <param name="request">The request.</param>
    /// <param name="tree">The translated <c>$select</c> and <c>$expand</c>.</param>
    /// <param name="filtered">The collection with its <c>$filter</c>, for the count.</param>
    /// <param name="ordered">The collection with its <c>$filter</c> and <c>$orderby</c>, for the page.</param>
    /// <returns>A task that completes when the response is written.</returns>
    internal static async Task WriteCollectionAsync<TContext, T>(ODataRequest<TContext> request, ExpandTree tree, ApiQuery<T> filtered, ApiQuery<T> ordered)
        where TContext : DbContext
        where T : class
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(tree);
        ArgumentNullException.ThrowIfNull(filtered);
        ArgumentNullException.ThrowIfNull(ordered);
        var window = ODataWindow.From(request);
        long? count = null;
        if (window.Count)
        {
            count = await ReadHandler.CountAsync(request, filtered).ConfigureAwait(false);
            if (count is null)
            {
                return;
            }
        }

        var size = window.PageSize(request.Options.PageSize);
        var result = await window.Page(ordered, size).Project(tree.Selection).ToListAsync(request.Http.RequestAborted).ConfigureAwait(false);
        if (result.Problem is { } problem)
        {
            await ODataErrors.WriteProblemAsync(request.Http, problem).ConfigureAwait(false);
            return;
        }

        var (rows, next) = window.Cut<object>(result.Value, size, request.Http.Request);
        await ResourceWriter.WriteExpandedFeedAsync(
            request.Http,
            request.Schema,
            request.ParsedUri(),
            tree.Root,
            rows,
            count,
            next,
            Links(request, requestIsCollection: true)).ConfigureAwait(false);
    }

    /// <summary>
    /// Writes one entity with its expansions, or has the caller answer when no visible entity is there.
    /// </summary>
    /// <typeparam name="TContext">The database context whose entities the API exposes.</typeparam>
    /// <typeparam name="T">The entity type.</typeparam>
    /// <param name="request">The request.</param>
    /// <param name="tree">The translated <c>$select</c> and <c>$expand</c>.</param>
    /// <param name="query">The query that yields the entity.</param>
    /// <param name="notFound">Writes the answer when the query yields no visible entity: <c>404</c> for a key, <c>204</c> for a reference.</param>
    /// <returns>A task that completes when the response is written.</returns>
    internal static async Task WriteSingleAsync<TContext, T>(ODataRequest<TContext> request, ExpandTree tree, ApiQuery<T> query, Func<Task> notFound)
        where TContext : DbContext
        where T : class
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(tree);
        ArgumentNullException.ThrowIfNull(query);
        ArgumentNullException.ThrowIfNull(notFound);
        var result = await query.Project(tree.Selection).FirstOrDefaultAsync(request.Http.RequestAborted).ConfigureAwait(false);
        if (result.Problem is { } problem)
        {
            await ODataErrors.WriteProblemAsync(request.Http, problem).ConfigureAwait(false);
        }
        else if (result.Value is { } item)
        {
            await ResourceWriter.WriteExpandedEntityAsync(request.Http, request.Schema, request.ParsedUri(), tree.Root, item, Links(request, requestIsCollection: false)).ConfigureAwait(false);
        }
        else
        {
            await notFound().ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Makes the builder of the next links of the request's expanded collections, from the request's own path.
    /// </summary>
    private static ExpandLinks Links<TContext>(ODataRequest<TContext> request, bool requestIsCollection)
        where TContext : DbContext
    {
        var serviceRoot = request.Parser.ServiceRoot;
        var path = (request.Http.Request.PathBase + request.Http.Request.Path).ToUriComponent();
        return new ExpandLinks(request.Schema, request.Options, serviceRoot, path[serviceRoot.AbsolutePath.Length..], requestIsCollection);
    }
}
