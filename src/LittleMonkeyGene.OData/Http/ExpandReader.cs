using System.Globalization;
using Microsoft.OData.UriParser;

namespace LittleMonkeyGene;

/// <summary>
/// Reads what a path addresses with its <c>$expand</c>: the query, with its filters, ordering and paging applied as a
/// read without <c>$expand</c> applies them, is projected through Core's guarded projection, which reads every
/// expanded navigation in the same operation with the filters of each expanded type at its place, and the concurrency
/// tokens of every versioned level. The result goes to <see cref="ResourceWriter"/>. A shape that could read more than
/// <see cref="ODataOptions.MaxExpandRows"/> rows is refused before any operation (<see cref="CheckWorstCase"/>), and a response never writes more than
/// <see cref="ODataOptions.MaxEntitiesPerResponse"/> entities: a page that would is cut short at the top level.
/// </summary>
internal static class ExpandReader
{
    /// <summary>
    /// Writes a collection with its expansions: a page of entities with <c>@odata.count</c> when asked for and a next
    /// link when more remain, counted and paged by the same rules as a read without <c>$expand</c>
    /// (<see cref="ReadHandler.CountAsync"/>, <see cref="ODataWindow.Page"/> and <see cref="ODataWindow.Cut"/>). The page
    /// ends before the first entity that, with its expansions, would take the response over
    /// <see cref="ODataOptions.MaxEntitiesPerResponse"/>, and its next link then skips only the entities written.
    /// </summary>
    /// <typeparam name="T">The entity type of the collection.</typeparam>
    /// <param name="request">The request.</param>
    /// <param name="tree">The translated <c>$select</c> and <c>$expand</c>.</param>
    /// <param name="filtered">The collection with its <c>$filter</c>, for the count.</param>
    /// <param name="ordered">The collection with its <c>$filter</c> and <c>$orderby</c>, for the page.</param>
    /// <returns>A task that completes when the response is written.</returns>
    /// <exception cref="ODataRequestException">The first entity alone is more than <see cref="ODataOptions.MaxEntitiesPerResponse"/> entities.</exception>
    internal static async Task WriteCollectionAsync<T>(ODataRequest request, ExpandTree tree, ApiQuery<T> filtered, ApiQuery<T> ordered)
        where T : class
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(tree);
        ArgumentNullException.ThrowIfNull(filtered);
        ArgumentNullException.ThrowIfNull(ordered);
        var window = ODataWindow.From(request);
        var size = window.PageSize(request.Options.PageSize);
        long? count = null;
        if (window.Count)
        {
            count = await ReadHandler.CountAsync(request, filtered).ConfigureAwait(false);
            if (count is null)
            {
                return;
            }
        }

        var result = await window.Page(ordered, size).Project(tree.Selection).ToListAsync(request.Http.RequestAborted).ConfigureAwait(false);
        if (result.Problem is { } problem)
        {
            await ODataErrors.WriteProblemAsync(request.Http, problem).ConfigureAwait(false);
            return;
        }

        var (rows, next) = window.Cut<object>(result.Value, size, request.Http.Request);

        // The pages are counted without links first, so that an entity the cap cuts away never has its links built:
        // a nested link of an entity the response does not write must not turn the cut page into a 400.
        var fit = Fit(request.Options, tree.Root, rows, ExpandPages.Plan(tree.Root, rows, links: null));
        if (fit < rows.Count)
        {
            rows = [.. rows.Take(fit)];
            next = window.NextLink(request.Http.Request, fit);
        }

        var pages = ExpandPages.Plan(tree.Root, rows, Links(request, tree.Root, requestIsCollection: true));
        await ResourceWriter.WriteExpandedFeedAsync(request.Http, request.Schema, request.ParsedUri(), tree.Root, rows, count, next, pages).ConfigureAwait(false);
    }

    /// <summary>
    /// Writes one entity with its expansions, or has the caller answer when no visible entity is there.
    /// </summary>
    /// <typeparam name="T">The entity type.</typeparam>
    /// <param name="request">The request.</param>
    /// <param name="tree">The translated <c>$select</c> and <c>$expand</c>.</param>
    /// <param name="query">The query that yields the entity.</param>
    /// <param name="notFound">Writes the answer when the query yields no visible entity: <c>404</c> for a key, <c>204</c> for a reference.</param>
    /// <returns>A task that completes when the response is written.</returns>
    /// <exception cref="ODataRequestException">The entity is more than <see cref="ODataOptions.MaxEntitiesPerResponse"/> entities with its expansions.</exception>
    internal static async Task WriteSingleAsync<T>(ODataRequest request, ExpandTree tree, ApiQuery<T> query, Func<Task> notFound)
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
            await WriteEntityAsync(request, tree, item).ConfigureAwait(false);
        }
        else
        {
            await notFound().ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Writes one entity already read with its expansions: the entity a read by key or reference found, or the one a
    /// function returned.
    /// </summary>
    /// <typeparam name="T">The entity type.</typeparam>
    /// <param name="request">The request.</param>
    /// <param name="tree">The translated <c>$select</c> and <c>$expand</c>.</param>
    /// <param name="item">The entity, as the projection built it.</param>
    /// <returns>A task that completes when the response is written.</returns>
    /// <exception cref="ODataRequestException">The entity is more than <see cref="ODataOptions.MaxEntitiesPerResponse"/> entities with its expansions.</exception>
    internal static Task WriteEntityAsync<T>(ODataRequest request, ExpandTree tree, T item)
        where T : class
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(tree);
        ArgumentNullException.ThrowIfNull(item);

        // A single entity is never cut, only refused: Fit throws when the one entity does not fit, and its result is
        // then always one.
        _ = Fit(request.Options, tree.Root, [item], ExpandPages.Plan(tree.Root, [item], links: null));
        var pages = ExpandPages.Plan(tree.Root, [item], Links(request, tree.Root, requestIsCollection: false));
        return ResourceWriter.WriteExpandedEntityAsync(request.Http, request.Schema, request.ParsedUri(), tree.Root, item, pages);
    }

    /// <summary>
    /// Writes a list of entities already read with their expansions, in the order given, as one page without a next
    /// link: the list of entities a function returned, which cannot be paged.
    /// </summary>
    /// <param name="request">The request.</param>
    /// <param name="tree">The translated <c>$select</c> and <c>$expand</c>.</param>
    /// <param name="rows">The entities, as the projection built them.</param>
    /// <returns>A task that completes when the response is written.</returns>
    /// <exception cref="ODataRequestException">The entities with their expansions are more than <see cref="ODataOptions.MaxEntitiesPerResponse"/> entities.</exception>
    internal static Task WriteListAsync(ODataRequest request, ExpandTree tree, IReadOnlyList<object> rows)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(tree);
        ArgumentNullException.ThrowIfNull(rows);
        if (Fit(request.Options, tree.Root, rows, ExpandPages.Plan(tree.Root, rows, links: null)) < rows.Count)
        {
            // A list cannot be cut short: there is no next page to send the rest to.
            throw ODataRequestException.BadRequest(string.Create(
                CultureInfo.InvariantCulture,
                $"$expand: the {rows.Count} {tree.Root.Set.Name} with their expansions are more than MaxEntitiesPerResponse ({request.Options.MaxEntitiesPerResponse}) entities; use a narrower $expand."));
        }

        var pages = ExpandPages.Plan(tree.Root, rows, Links(request, tree.Root, requestIsCollection: true));
        return ResourceWriter.WriteExpandedFeedAsync(request.Http, request.Schema, request.ParsedUri(), tree.Root, rows, null, null, pages);
    }

    /// <summary>
    /// Refuses a shape whose worst case (<see cref="ExpandCost.WorstCase"/>) is more than
    /// <see cref="ODataOptions.MaxExpandRows"/> rows. <see cref="ReadHandler"/> calls it with the translation of
    /// <c>$expand</c>, before anything is read, the anchor's check included.
    /// </summary>
    /// <param name="options">The limits of the endpoint.</param>
    /// <param name="tree">The translated <c>$select</c> and <c>$expand</c>.</param>
    /// <param name="rootTake">The most top-level entities the read takes: the page size and one more for a collection, one for an entity.</param>
    /// <exception cref="ODataRequestException">The shape could read more than <see cref="ODataOptions.MaxExpandRows"/> rows.</exception>
    internal static void CheckWorstCase(ODataOptions options, ExpandTree tree, int rootTake)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(tree);
        var rows = ExpandCost.WorstCase(tree, rootTake);
        if (rows > options.MaxExpandRows)
        {
            throw ODataRequestException.BadRequest(string.Create(
                CultureInfo.InvariantCulture,
                $"$expand: this request could read up to {rows} rows, more than MaxExpandRows ({options.MaxExpandRows}); use a smaller $top or a narrower $expand."));
        }
    }

    /// <summary>
    /// Gives the resource path of a request, relative to the service root, without a trailing slash, so that a key
    /// or a navigation can be appended to it: <c>/odata/Orders/</c> under <c>/odata/</c> is <c>Orders</c>.
    /// </summary>
    /// <param name="serviceRoot">The service root, ending in a slash, which the handler takes from the request's own path.</param>
    /// <param name="path">The request's path, encoded, the path base included.</param>
    /// <returns>The resource path.</returns>
    /// <exception cref="InvalidOperationException">The path does not start with the service root's path.</exception>
    internal static string ResourcePath(Uri serviceRoot, string path)
    {
        ArgumentNullException.ThrowIfNull(serviceRoot);
        ArgumentNullException.ThrowIfNull(path);
        var root = serviceRoot.AbsolutePath;
        return path.StartsWith(root, StringComparison.Ordinal)
            ? path[root.Length..].TrimEnd('/')
            : throw new InvalidOperationException($"The request path '{path}' does not start with the service root '{root}'.");
    }

    /// <summary>
    /// Gives how many of the top-level entities fit in one response: those whose entities, each counted with what is
    /// written below it (<see cref="ExpandPages.Count"/>), stay within
    /// <see cref="ODataOptions.MaxEntitiesPerResponse"/> together.
    /// </summary>
    /// <exception cref="ODataRequestException">The first entity alone does not fit.</exception>
    private static int Fit(ODataOptions options, ExpandLevel root, IReadOnlyList<object> items, ExpandPages pages)
    {
        var total = 0L;
        for (var i = 0; i < items.Count; i++)
        {
            total += pages.Count(root, items[i]);
            if (total <= options.MaxEntitiesPerResponse)
            {
                continue;
            }

            if (i == 0)
            {
                throw ODataRequestException.BadRequest(string.Create(
                    CultureInfo.InvariantCulture,
                    $"$expand: one {root.Set.Name} with its expansions is more than MaxEntitiesPerResponse ({options.MaxEntitiesPerResponse}) entities; use a smaller nested $top or a narrower $expand."));
            }

            return i;
        }

        return items.Count;
    }

    /// <summary>
    /// Makes the builder of the next links of the request's expanded collections, from the request's own path. The
    /// result of an operation is addressed through its entity set instead, since no key can follow an operation.
    /// </summary>
    private static ExpandLinks Links(ODataRequest request, ExpandLevel root, bool requestIsCollection)
    {
        var serviceRoot = request.Parser.ServiceRoot;
        if (request.Path.Any(s => s is OperationSegment or OperationImportSegment))
        {
            return new ExpandLinks(request.Options, serviceRoot, Uri.EscapeDataString(root.EdmSet.Name), requestIsCollection: true);
        }

        var path = (request.Http.Request.PathBase + request.Http.Request.Path).ToUriComponent();
        return new ExpandLinks(request.Options, serviceRoot, ResourcePath(serviceRoot, path), requestIsCollection);
    }
}
