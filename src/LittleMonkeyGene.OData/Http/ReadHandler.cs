using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Linq.Expressions;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.OData.Edm;
using Microsoft.OData.UriParser;

namespace LittleMonkeyGene;

/// <summary>
/// Reads what a path addresses, from an entity set through keys and navigations, through the request's caller, so that
/// every filter and authorizer of the hook pipeline applies at every place of the path. <c>$filter</c> and <c>$orderby</c> become
/// <see cref="ApiQuery{T}"/> steps; <c>$select</c> only shapes the response, and <c>$expand</c> projects the result
/// through Core's guarded projection (<see cref="ExpandReader"/>). Every construct that is refused is
/// refused before any operation runs. The entities of a set with concurrency tokens are read with them, so that each
/// carries its ETag.
/// </summary>
internal static class ReadHandler
{
    /// <summary>
    /// Reads what the request's path addresses and writes it as OData JSON, or writes the problem that stopped it.
    /// </summary>
    /// <typeparam name="TContext">The database context whose entities the API exposes.</typeparam>
    /// <param name="request">The request, whose path starts at an entity set and goes on through keys and navigations.</param>
    /// <returns>A task that completes when the response is written.</returns>
    /// <exception cref="ODataRequestException">The path or a query option is not supported.</exception>
    internal static Task ReadAsync<[DynamicallyAccessedMembers(Trimming.ContextMembers)] TContext>(ODataRequest<TContext> request)
        where TContext : DbContext
    {
        ArgumentNullException.ThrowIfNull(request);
        var navigations = ODataPaths.Navigations(request.Path);
        if (navigations > request.Options.MaxPathNavigations)
        {
            throw ODataRequestException.BadRequest(
                $"The path has {navigations} navigations; at most {request.Options.MaxPathNavigations} are allowed (ODataOptions.MaxPathNavigations).");
        }

        var all = request.Path.ToList();
        var countOnly = all is [.., CountSegment];
        var segments = countOnly ? all[..^1] : all;
        var single = segments[^1] switch
        {
            KeySegment => true,
            NavigationPropertySegment navigation => !navigation.NavigationProperty.Type.IsCollection(),
            _ => false,
        };
        if (countOnly && single)
        {
            throw ODataRequestException.BadRequest("$count applies to collections only.");
        }

        ODataQueryOptions.Check(request.Http.Request, single, countOnly);
        ODataWindow.From(request);
        return new PathWalker<TContext>(request, segments, countOnly).WalkAsync();
    }

    /// <summary>
    /// Writes what a read path addresses. The query options are translated first, so that a refused one is refused
    /// before any operation runs; then the anchor's existence is checked, as an operation of its own, so that a path
    /// through an entity that is missing or hidden is <c>404</c>, never an empty collection, a count of zero or
    /// <c>204</c>. Then a collection is written with its count, paging and next link; an entity by key that no visible
    /// entity has is <c>404</c>; a single-valued navigation with no visible target is <c>204</c>.
    /// </summary>
    /// <typeparam name="TContext">The database context whose entities the API exposes.</typeparam>
    /// <typeparam name="T">The entity type at the end of the path.</typeparam>
    /// <param name="request">The request.</param>
    /// <param name="target">What the path addresses.</param>
    /// <param name="countOnly">Whether the path ends in <c>$count</c>, which answers the number alone.</param>
    /// <returns>A task that completes when the response is written.</returns>
    internal static async Task ReadTargetAsync<[DynamicallyAccessedMembers(Trimming.ContextMembers)] TContext, [DynamicallyAccessedMembers(Trimming.EntityMembers)] T>(
        ODataRequest<TContext> request,
        ODataReadTarget<T> target,
        bool countOnly)
        where TContext : DbContext
        where T : class
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(target);
        var properties = ODataQueryOptions.Selection(request, target.Set, target.EdmSet.EntityType);
        var versioned = request.Schema.HasConcurrency(target.Set);
        var filtered = target.End == ODataReadEnd.Collection ? Filter(request, target.Set, target.Query) : target.Query;
        var ordered = target.End == ODataReadEnd.Collection ? OrderBy(request, target.Set, filtered) : filtered;
        var expansion = Expansion(request, target);
        if (target.Anchor is { } anchor && !await ExistsAsync(request, anchor).ConfigureAwait(false))
        {
            return;
        }

        if (expansion is not null)
        {
            await ReadExpandedAsync(request, target, expansion, filtered, ordered).ConfigureAwait(false);
            return;
        }

        if (target.End == ODataReadEnd.Collection)
        {
            await WriteCollectionAsync(request, target.EdmSet, properties, filtered, ordered, versioned, countOnly).ConfigureAwait(false);
            return;
        }

        var result = await ODataRows.FirstOrDefaultAsync(target.Query, versioned, request.Http.RequestAborted).ConfigureAwait(false);
        if (result.Problem is { } problem)
        {
            await ODataErrors.WriteProblemAsync(request.Http, problem).ConfigureAwait(false);
        }
        else if (result.Value is { } item)
        {
            await ResourceWriter.WriteEntityAsync(request.Http, request.Schema, request.ParsedUri(), target.EdmSet, properties, item).ConfigureAwait(false);
        }
        else
        {
            await WriteMissingAsync(request, target).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Makes the predicate that picks the entity with a key: one equality per key part, each value a parameter.
    /// </summary>
    /// <typeparam name="T">The entity type.</typeparam>
    /// <param name="schema">The schema the key was parsed against.</param>
    /// <param name="set">The set's descriptor.</param>
    /// <param name="key">The key.</param>
    /// <returns>The predicate.</returns>
    internal static Expression<Func<T, bool>> ByKey<T>(ODataSchema schema, ODataEntitySet<T> set, KeySegment key)
        where T : class
    {
        // One equality per key part, each literal a parameter, as in $filter.
        var parts = new List<(IPropertyDescriptor Property, object? Value)>();
        foreach (var part in key.Keys)
        {
            var property = schema.Property(set, part.Key)
                ?? throw new InvalidOperationException($"The key property '{part.Key}' of '{set.Name}' has no descriptor.");
            parts.Add((property, part.Value));
        }

        return KeyPredicate.Of<T>(parts);
    }

    /// <summary>
    /// Counts the rows of a collection for <c>$count</c> or <c>@odata.count</c>, as an operation of its own over the
    /// filtered rows without paging, and writes the problem that stopped it.
    /// </summary>
    /// <typeparam name="TContext">The database context whose entities the API exposes.</typeparam>
    /// <typeparam name="T">The entity type of the collection.</typeparam>
    /// <param name="request">The request.</param>
    /// <param name="filtered">The collection with its <c>$filter</c>.</param>
    /// <returns>The count, or <see langword="null"/> when the count failed and its problem has been written.</returns>
    internal static async Task<long?> CountAsync<TContext, T>(ODataRequest<TContext> request, ApiQuery<T> filtered)
        where TContext : DbContext
        where T : class
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(filtered);
        var counted = await filtered.CountAsync(request.Http.RequestAborted).ConfigureAwait(false);
        if (counted.Problem is { } problem)
        {
            await ODataErrors.WriteProblemAsync(request.Http, problem).ConfigureAwait(false);
            return null;
        }

        return counted.Value;
    }

    /// <summary>
    /// Translates the request's <c>$expand</c>, or gives <see langword="null"/> when it expands nothing, so that a read
    /// without one keeps its own path. A translation whose worst case is over <see cref="ODataOptions.MaxExpandRows"/>
    /// is refused here, before any operation runs.
    /// </summary>
    /// <typeparam name="TContext">The database context whose entities the API exposes.</typeparam>
    /// <typeparam name="T">The entity type at the end of the path.</typeparam>
    /// <param name="request">The request; its filter budget is spent on the translation, so it is translated once.</param>
    /// <param name="target">What the path addresses.</param>
    /// <returns>The translation, or <see langword="null"/> when the request expands nothing.</returns>
    /// <exception cref="ODataRequestException">The expansion is refused.</exception>
    internal static ExpandTree? Expansion<TContext, [DynamicallyAccessedMembers(Trimming.EntityMembers)] T>(ODataRequest<TContext> request, ODataReadTarget<T> target)
        where TContext : DbContext
        where T : class
    {
        if (request.Parser.ParseSelectAndExpand() is not { } clause || !clause.SelectedItems.Any(item => item is ExpandedNavigationSelectItem or ExpandedReferenceSelectItem or ExpandedCountSelectItem))
        {
            return null;
        }

        var tree = ExpandTranslator.Translate(request.Schema, request.Options, target.Set, target.EdmSet, clause, limitInDatabase: ExpandTranslator.LimitsInDatabase(request.Options, request.Schema.ProviderName), request.Filters);
        if (target.Navigations + tree.Selection.Depth > request.Options.MaxPathNavigations)
        {
            throw ODataRequestException.BadRequest(
                $"$expand: the path has {target.Navigations} navigations and the expansion {tree.Selection.Depth} more; at most {request.Options.MaxPathNavigations} are allowed together (ODataOptions.MaxPathNavigations).");
        }

        // Before the anchor's check, so that a shape too wide for any anchor is refused before any operation runs.
        var rootTake = target.End == ODataReadEnd.Collection ? ODataWindow.From(request).PageSize(request.Options.PageSize) + 1 : 1;
        ExpandReader.CheckWorstCase(request.Options, tree, rootTake);
        return tree;
    }

    /// <summary>
    /// Writes what a read path addresses with its expansions: a collection with its paging, or the one entity, whose
    /// absence is <c>404</c> for a key and <c>204</c> for a reference, as without <c>$expand</c>.
    /// </summary>
    private static Task ReadExpandedAsync<TContext, [DynamicallyAccessedMembers(Trimming.EntityMembers)] T>(
        ODataRequest<TContext> request,
        ODataReadTarget<T> target,
        ExpandTree tree,
        ApiQuery<T> filtered,
        ApiQuery<T> ordered)
        where TContext : DbContext
        where T : class
    {
        if (target.End == ODataReadEnd.Collection)
        {
            return ExpandReader.WriteCollectionAsync(request, tree, filtered, ordered);
        }

        return ExpandReader.WriteSingleAsync(request, tree, target.Query, () => WriteMissingAsync(request, target));
    }

    /// <summary>
    /// Answers a read of one entity that found no visible entity: <c>404</c> naming the key for an entity by key,
    /// <c>204</c> for a single-valued navigation, whose null target and hidden target look the same.
    /// </summary>
    private static Task WriteMissingAsync<TContext, [DynamicallyAccessedMembers(Trimming.EntityMembers)] T>(ODataRequest<TContext> request, ODataReadTarget<T> target)
        where TContext : DbContext
        where T : class
    {
        if (target.End == ODataReadEnd.Key)
        {
            return ODataErrors.WriteProblemAsync(request.Http, KeyText.NotFound(target.Set.Name, request.Schema.KeyOf(target.Set, target.Key!)));
        }

        request.Http.Response.StatusCode = StatusCodes.Status204NoContent;
        ODataHeaders.SetVersion(request.Http.Response);
        return Task.CompletedTask;
    }

    /// <summary>
    /// Checks that the anchor of a path is visible, and writes the problem that stopped the check, or the anchor's
    /// <c>404</c>, when it is not.
    /// </summary>
    private static async Task<bool> ExistsAsync<TContext>(ODataRequest<TContext> request, PathAnchor anchor)
        where TContext : DbContext
    {
        var result = await anchor.ExistsAsync(request.Http.RequestAborted).ConfigureAwait(false);
        if (result.Problem is { } problem)
        {
            await ODataErrors.WriteProblemAsync(request.Http, problem).ConfigureAwait(false);
            return false;
        }

        if (!result.Value)
        {
            await ODataErrors.WriteProblemAsync(request.Http, anchor.NotFound).ConfigureAwait(false);
            return false;
        }

        return true;
    }

    private static ApiQuery<T> Filter<TContext, T>(ODataRequest<TContext> request, ODataEntitySet<T> set, ApiQuery<T> query)
        where TContext : DbContext
        where T : class
        => request.Parser.ParseFilter() is { } filter
            ? query.Where(FilterTranslator.Translate(filter, set, request.Schema, request.Options.MaxFilterNodeCount, request.Filters, nested: false))
            : query;

    private static ApiQuery<T> OrderBy<TContext, T>(ODataRequest<TContext> request, ODataEntitySet<T> set, ApiQuery<T> query)
        where TContext : DbContext
        where T : class
        => request.Parser.ParseOrderBy() is { } clause
            ? OrderByTranslator.Apply(request.Schema, set, query, clause)
            : query;

    /// <summary>
    /// Writes a collection: the count alone for <c>$count</c>, otherwise a page of rows with <c>@odata.count</c> when
    /// asked for and a next link when more remain. The count is an operation of its own, over the filtered rows
    /// without paging; the rows are one more than the page, to learn whether another page follows. With
    /// <paramref name="versioned"/>, each row is read with its concurrency token.
    /// </summary>
    private static async Task WriteCollectionAsync<TContext, T>(
        ODataRequest<TContext> request,
        IEdmEntitySetBase edmSet,
        IReadOnlyList<ODataProperty<T>> properties,
        ApiQuery<T> filtered,
        ApiQuery<T> ordered,
        bool versioned,
        bool countOnly)
        where TContext : DbContext
        where T : class
    {
        var window = ODataWindow.From(request);
        long? count = null;
        if (countOnly || window.Count)
        {
            count = await CountAsync(request, filtered).ConfigureAwait(false);
            if (count is null)
            {
                return;
            }
        }

        if (countOnly)
        {
            request.Http.Response.StatusCode = StatusCodes.Status200OK;
            request.Http.Response.ContentType = "text/plain; charset=utf-8";
            ODataHeaders.SetVersion(request.Http.Response);
            await request.Http.Response.WriteAsync(count!.Value.ToString(CultureInfo.InvariantCulture), request.Http.RequestAborted).ConfigureAwait(false);
            return;
        }

        var size = window.PageSize(request.Options.PageSize);
        var result = await ODataRows.ListAsync(window.Page(ordered, size), versioned, request.Http.RequestAborted).ConfigureAwait(false);
        if (result.Problem is { } problem)
        {
            await ODataErrors.WriteProblemAsync(request.Http, problem).ConfigureAwait(false);
            return;
        }

        var (rows, next) = window.Cut(result.Value, size, request.Http.Request);
        await ResourceWriter.WriteFeedAsync(
            request.Http,
            request.Schema,
            request.ParsedUri(),
            edmSet,
            properties,
            rows,
            window.Count ? count : null,
            next).ConfigureAwait(false);
    }
}
