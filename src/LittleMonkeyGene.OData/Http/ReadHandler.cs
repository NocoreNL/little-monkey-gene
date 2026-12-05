using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Linq.Expressions;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.OData.Edm;
using Microsoft.OData.UriParser;

namespace LittleMonkeyGene;

/// <summary>
/// Reads an entity set, an entity by key, or a navigation of an entity by key, through the request's caller, so that
/// every filter and authorizer of the hook pipeline applies. <c>$filter</c> and <c>$orderby</c> become
/// <see cref="ApiQuery{T}"/> steps; <c>$select</c> only shapes the response. Every construct that is refused is
/// refused before any operation runs. The entities of a set with concurrency tokens are read with them, so that each
/// carries its ETag.
/// </summary>
internal static class ReadHandler
{
    /// <summary>
    /// Reads what the request's path addresses and writes it as OData JSON, or writes the problem that stopped it.
    /// </summary>
    /// <typeparam name="TContext">The database context whose entities the API exposes.</typeparam>
    /// <param name="request">The request, whose path ends in an entity set, a key or a navigation.</param>
    /// <returns>A task that completes when the response is written.</returns>
    /// <exception cref="ODataRequestException">The path or a query option is not supported.</exception>
    internal static Task ReadAsync<[DynamicallyAccessedMembers(Trimming.ContextMembers)] TContext>(ODataRequest<TContext> request)
        where TContext : DbContext
    {
        ArgumentNullException.ThrowIfNull(request);
        var all = request.Path.ToList();
        var countOnly = all is [.., CountSegment];
        var segments = countOnly ? all[..^1] : all;
        var single = segments switch
        {
            [EntitySetSegment] => false,
            [EntitySetSegment, KeySegment] => true,
            [EntitySetSegment, KeySegment, NavigationPropertySegment navigation] => !navigation.NavigationProperty.Type.IsCollection(),
            _ => throw ODataRequestException.BadRequest(
                $"The path '{request.Http.Request.Path}' is not supported; an entity set, an entity by key, or a navigation of an entity by key can be read."),
        };
        if (countOnly && single)
        {
            throw ODataRequestException.BadRequest("$count applies to collections only.");
        }

        ODataQueryOptions.Check(request.Http.Request, single, countOnly);
        ODataWindow.From(request);
        var set = request.Schema.FindSet(((EntitySetSegment)segments[0]).EntitySet)
            ?? throw new InvalidOperationException($"The entity set '{segments[0].Identifier}' has no descriptor.");
        return set.AcceptAsync(new Reader<TContext>(request, segments, countOnly));
    }

    /// <summary>
    /// Reads an entity set.
    /// </summary>
    /// <typeparam name="TContext">The database context whose entities the API exposes.</typeparam>
    /// <typeparam name="T">The entity type of the set.</typeparam>
    /// <param name="request">The request.</param>
    /// <param name="set">The set's descriptor.</param>
    /// <param name="edmSet">The set in the EDM model.</param>
    /// <param name="countOnly">Whether the request is <c>{set}/$count</c>, which answers the number alone.</param>
    /// <returns>A task that completes when the response is written.</returns>
    internal static async Task ReadSetAsync<[DynamicallyAccessedMembers(Trimming.ContextMembers)] TContext, [DynamicallyAccessedMembers(Trimming.EntityMembers)] T>(
        ODataRequest<TContext> request,
        ODataEntitySet<T> set,
        IEdmEntitySetBase edmSet,
        bool countOnly = false)
        where TContext : DbContext
        where T : class
    {
        var properties = ODataQueryOptions.Selection(request, set, edmSet.EntityType);
        var filtered = Filter(request, set, request.Caller.Query<T>());
        var ordered = OrderBy(request, set, filtered);
        await WriteCollectionAsync(request, edmSet, properties, filtered, ordered, request.Schema.HasConcurrency(set), countOnly).ConfigureAwait(false);
    }

    /// <summary>
    /// Reads an entity by key: <c>404</c> when no visible entity has the key.
    /// </summary>
    /// <typeparam name="TContext">The database context whose entities the API exposes.</typeparam>
    /// <typeparam name="T">The entity type of the set.</typeparam>
    /// <param name="request">The request.</param>
    /// <param name="set">The set's descriptor.</param>
    /// <param name="edmSet">The set in the EDM model.</param>
    /// <param name="key">The key.</param>
    /// <returns>A task that completes when the response is written.</returns>
    internal static async Task ReadKeyAsync<[DynamicallyAccessedMembers(Trimming.ContextMembers)] TContext, [DynamicallyAccessedMembers(Trimming.EntityMembers)] T>(
        ODataRequest<TContext> request,
        ODataEntitySet<T> set,
        IEdmEntitySetBase edmSet,
        KeySegment key)
        where TContext : DbContext
        where T : class
    {
        var properties = ODataQueryOptions.Selection(request, set, edmSet.EntityType);
        var result = await ODataRows.FirstOrDefaultAsync(
            request.Caller.Query<T>().Where(ByKey(request.Schema, set, key)),
            request.Schema.HasConcurrency(set),
            request.Http.RequestAborted).ConfigureAwait(false);
        if (result.Problem is { } problem)
        {
            await ODataErrors.WriteProblemAsync(request.Http, problem).ConfigureAwait(false);
        }
        else if (result.Value is { } item)
        {
            await ResourceWriter.WriteEntityAsync(request.Http, request.Schema, request.ParsedUri(), edmSet, properties, item).ConfigureAwait(false);
        }
        else
        {
            await NotFoundAsync(request, set, key).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Reads a navigation of an entity by key. The parent is checked first, as an operation of its own: a parent
    /// that is not visible is <c>404</c>. Then a single-valued navigation with no visible target is <c>204</c>, and a
    /// collection with no visible elements is an empty collection.
    /// </summary>
    /// <typeparam name="TContext">The database context whose entities the API exposes.</typeparam>
    /// <typeparam name="TParent">The entity type of the parent's set.</typeparam>
    /// <param name="request">The request.</param>
    /// <param name="set">The parent set's descriptor.</param>
    /// <param name="key">The parent's key.</param>
    /// <param name="segment">The navigation.</param>
    /// <param name="countOnly">Whether the request ends in <c>$count</c>, which answers the number alone.</param>
    /// <returns>A task that completes when the response is written.</returns>
    internal static Task ReadNavigationAsync<[DynamicallyAccessedMembers(Trimming.ContextMembers)] TContext, [DynamicallyAccessedMembers(Trimming.EntityMembers)] TParent>(
        ODataRequest<TContext> request,
        ODataEntitySet<TParent> set,
        KeySegment key,
        NavigationPropertySegment segment,
        bool countOnly = false)
        where TContext : DbContext
        where TParent : class
    {
        var name = segment.NavigationProperty.Name;
        var navigation = request.Schema.Navigation(set, name) as ODataNavigation<TParent>
            ?? throw new InvalidOperationException($"The navigation '{name}' of '{set.Name}' is in the EDM model but has no descriptor.");
        var edmSet = segment.NavigationSource as IEdmEntitySetBase
            ?? throw new InvalidOperationException($"The navigation '{name}' of '{set.Name}' is not bound to an entity set.");
        var parents = request.Caller.Query<TParent>().Where(ByKey(request.Schema, set, key));
        return navigation.AcceptAsync(new NavigationReader<TContext, TParent>(request, set, key, parents, edmSet, countOnly));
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
    /// Answers a key that no visible entity has with <c>404</c> and the message a write by key gives, the key formatted
    /// as the core formats it.
    /// </summary>
    private static Task NotFoundAsync<[DynamicallyAccessedMembers(Trimming.ContextMembers)] TContext, T>(ODataRequest<TContext> request, ODataEntitySet<T> set, KeySegment key)
        where TContext : DbContext
        where T : class
        => ODataErrors.WriteProblemAsync(request.Http, KeyText.NotFound(set.Name, request.Schema.KeyOf(set, key)));

    private static ApiQuery<T> Filter<TContext, T>(ODataRequest<TContext> request, ODataEntitySet<T> set, ApiQuery<T> query)
        where TContext : DbContext
        where T : class
        => request.Parser.ParseFilter() is { } filter
            ? query.Where(FilterTranslator.Translate(filter, set, request.Schema, request.Options.MaxFilterNodeCount, request.Options.MaxFilterNavigationCount))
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
            var counted = await filtered.CountAsync(request.Http.RequestAborted).ConfigureAwait(false);
            if (counted.Problem is { } countProblem)
            {
                await ODataErrors.WriteProblemAsync(request.Http, countProblem).ConfigureAwait(false);
                return;
            }

            count = counted.Value;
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
        var page = ordered;
        if (window.Skip > 0)
        {
            page = page.Skip(window.Skip);
        }

        var result = await ODataRows.ListAsync(page.Take(size + 1), versioned, request.Http.RequestAborted).ConfigureAwait(false);
        if (result.Problem is { } problem)
        {
            await ODataErrors.WriteProblemAsync(request.Http, problem).ConfigureAwait(false);
            return;
        }

        var rows = result.Value;
        var more = rows.Count > size && (window.Top is not { } top || top > size);
        var next = more ? window.NextLink(request.Http.Request, size) : null;
        await ResourceWriter.WriteFeedAsync(
            request.Http,
            request.Schema,
            request.ParsedUri(),
            edmSet,
            properties,
            rows.Count > size ? [.. rows.Take(size)] : rows,
            window.Count ? count : null,
            next).ConfigureAwait(false);
    }

    private static ODataEntitySet<TChild> ChildSet<TChild>(ODataSchema schema)
        where TChild : class
        => schema.FindSet(typeof(TChild)) as ODataEntitySet<TChild>
            ?? throw new InvalidOperationException($"{typeof(TChild).Name} has no entity set.");

    /// <summary>
    /// Reads at the set's entity type what the path addresses.
    /// </summary>
    private sealed class Reader<[DynamicallyAccessedMembers(Trimming.ContextMembers)] TContext>(
        ODataRequest<TContext> request,
        List<ODataPathSegment> segments,
        bool countOnly) : IODataSetVisitor
        where TContext : DbContext
    {
        public Task VisitAsync<[DynamicallyAccessedMembers(Trimming.EntityMembers)] T>(ODataEntitySet<T> set)
            where T : class
            => segments switch
            {
                [EntitySetSegment root] => ReadSetAsync(request, set, root.EntitySet, countOnly),
                [EntitySetSegment root, KeySegment key] => ReadKeyAsync(request, set, root.EntitySet, key),
                [_, KeySegment key, NavigationPropertySegment navigation] => ReadNavigationAsync(request, set, key, navigation, countOnly),
                _ => throw new UnreachableException(),
            };
    }

    /// <summary>
    /// Reads a navigation at its target type.
    /// </summary>
    private sealed class NavigationReader<[DynamicallyAccessedMembers(Trimming.ContextMembers)] TContext, TParent>(
        ODataRequest<TContext> request,
        ODataEntitySet<TParent> set,
        KeySegment key,
        ApiQuery<TParent> parents,
        IEdmEntitySetBase edmSet,
        bool countOnly) : IODataNavigationVisitor<TParent>
        where TContext : DbContext
        where TParent : class
    {
        public async Task VisitReferenceAsync<[DynamicallyAccessedMembers(Trimming.EntityMembers)] TChild>(ODataReference<TParent, TChild> reference)
            where TChild : class
        {
            var child = ChildSet<TChild>(request.Schema);
            var properties = ODataQueryOptions.Selection(request, child, edmSet.EntityType);
            if (!await ParentIsVisibleAsync().ConfigureAwait(false))
            {
                return;
            }

            var result = await ODataRows.FirstOrDefaultAsync(
                parents.Select(reference.Template),
                request.Schema.HasConcurrency(child),
                request.Http.RequestAborted).ConfigureAwait(false);
            if (result.Problem is { } problem)
            {
                await ODataErrors.WriteProblemAsync(request.Http, problem).ConfigureAwait(false);
            }
            else if (result.Value is { } item)
            {
                await ResourceWriter.WriteEntityAsync(request.Http, request.Schema, request.ParsedUri(), edmSet, properties, item).ConfigureAwait(false);
            }
            else
            {
                // A null reference and a hidden target look the same.
                request.Http.Response.StatusCode = StatusCodes.Status204NoContent;
                ODataHeaders.SetVersion(request.Http.Response);
            }
        }

        public async Task VisitCollectionAsync<[DynamicallyAccessedMembers(Trimming.EntityMembers)] TChild>(ODataCollection<TParent, TChild> collection)
            where TChild : class
        {
            var children = ChildSet<TChild>(request.Schema);
            var properties = ODataQueryOptions.Selection(request, children, edmSet.EntityType);
            var filtered = Filter(request, children, parents.SelectMany(collection.Template));
            var ordered = OrderBy(request, children, filtered);
            if (!await ParentIsVisibleAsync().ConfigureAwait(false))
            {
                return;
            }

            await WriteCollectionAsync(request, edmSet, properties, filtered, ordered, request.Schema.HasConcurrency(children), countOnly).ConfigureAwait(false);
        }

        private async Task<bool> ParentIsVisibleAsync()
        {
            var result = await parents.AnyAsync(request.Http.RequestAborted).ConfigureAwait(false);
            if (result.Problem is { } problem)
            {
                await ODataErrors.WriteProblemAsync(request.Http, problem).ConfigureAwait(false);
                return false;
            }

            if (!result.Value)
            {
                await NotFoundAsync(request, set, key).ConfigureAwait(false);
                return false;
            }

            return true;
        }
    }
}
