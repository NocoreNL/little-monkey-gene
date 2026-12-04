using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Linq.Expressions;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.OData;
using Microsoft.OData.Edm;
using Microsoft.OData.UriParser;

namespace LittleMonkeyGene;

/// <summary>
/// Reads an entity set, an entity by key, or a navigation of an entity by key, through the request's caller, so that
/// every filter and authorizer of the hook pipeline applies. <c>$filter</c> and <c>$orderby</c> become
/// <see cref="ApiQuery{T}"/> steps; <c>$select</c> only shapes the response. Every construct that is refused is
/// refused before any operation runs.
/// </summary>
internal static class ReadHandler
{
    /// <summary>
    /// Reads what the request's path addresses and writes it as OData JSON, or writes the problem that stopped it.
    /// </summary>
    /// <typeparam name="TContext">The database context whose entities the API exposes.</typeparam>
    /// <param name="request">The request, whose path ends in an entity set, a key or a navigation.</param>
    /// <returns>A task that completes when the response is written.</returns>
    /// <exception cref="ODataTranslationException">The path or a query option is not supported.</exception>
    internal static Task ReadAsync<[DynamicallyAccessedMembers(Trimming.ContextMembers)] TContext>(ODataRequest<TContext> request)
        where TContext : DbContext
    {
        ArgumentNullException.ThrowIfNull(request);
        var segments = request.Path.ToList();
        var single = segments switch
        {
            [EntitySetSegment] => false,
            [EntitySetSegment, KeySegment] => true,
            [EntitySetSegment, KeySegment, NavigationPropertySegment navigation] => !navigation.NavigationProperty.Type.IsCollection(),
            _ => throw new ODataTranslationException(
                $"The path '{request.Http.Request.Path}' is not supported; an entity set, an entity by key, or a navigation of an entity by key can be read."),
        };
        CheckOptions(request.Http.Request, single);
        var set = request.Schema.FindSet(((EntitySetSegment)segments[0]).EntitySet)
            ?? throw new InvalidOperationException($"The entity set '{segments[0].Identifier}' has no descriptor.");
        return set.AcceptAsync(new Reader<TContext>(request, segments));
    }

    /// <summary>
    /// Reads an entity set.
    /// </summary>
    /// <typeparam name="TContext">The database context whose entities the API exposes.</typeparam>
    /// <typeparam name="T">The entity type of the set.</typeparam>
    /// <param name="request">The request.</param>
    /// <param name="set">The set's descriptor.</param>
    /// <param name="edmSet">The set in the EDM model.</param>
    /// <returns>A task that completes when the response is written.</returns>
    internal static async Task ReadSetAsync<[DynamicallyAccessedMembers(Trimming.ContextMembers)] TContext, [DynamicallyAccessedMembers(Trimming.EntityMembers)] T>(
        ODataRequest<TContext> request,
        ODataEntitySet<T> set,
        IEdmEntitySetBase edmSet)
        where TContext : DbContext
        where T : class
    {
        var properties = Selection(request, set, edmSet.EntityType);
        var query = Shape(request, set, request.Caller.Query<T>());
        var result = await query.ToListAsync(request.Http.RequestAborted).ConfigureAwait(false);
        if (result.Problem is { } problem)
        {
            await ODataErrors.WriteProblemAsync(request.Http, problem).ConfigureAwait(false);
            return;
        }

        await ResourceWriter.WriteFeedAsync(request.Http, request.Schema, ParsedUri(request), edmSet, properties, result.Value).ConfigureAwait(false);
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
        var properties = Selection(request, set, edmSet.EntityType);
        var result = await request.Caller.Query<T>().Where(KeyPredicate(set, key)).FirstOrDefaultAsync(request.Http.RequestAborted).ConfigureAwait(false);
        if (result.Problem is { } problem)
        {
            await ODataErrors.WriteProblemAsync(request.Http, problem).ConfigureAwait(false);
        }
        else if (result.Value is { } item)
        {
            await ResourceWriter.WriteEntityAsync(request.Http, request.Schema, ParsedUri(request), edmSet, properties, item).ConfigureAwait(false);
        }
        else
        {
            await NotFoundAsync(request.Http, set).ConfigureAwait(false);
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
    /// <returns>A task that completes when the response is written.</returns>
    internal static Task ReadNavigationAsync<[DynamicallyAccessedMembers(Trimming.ContextMembers)] TContext, [DynamicallyAccessedMembers(Trimming.EntityMembers)] TParent>(
        ODataRequest<TContext> request,
        ODataEntitySet<TParent> set,
        KeySegment key,
        NavigationPropertySegment segment)
        where TContext : DbContext
        where TParent : class
    {
        var name = segment.NavigationProperty.Name;
        var navigation = request.Schema.IsExposed(set, name) && set.FindNavigation(name) is { } found
            ? found
            : throw new InvalidOperationException($"The navigation '{name}' of '{set.Name}' is in the EDM model but has no descriptor.");
        var edmSet = segment.NavigationSource as IEdmEntitySetBase
            ?? throw new InvalidOperationException($"The navigation '{name}' of '{set.Name}' is not bound to an entity set.");
        var parents = request.Caller.Query<TParent>().Where(KeyPredicate(set, key));
        return navigation.AcceptAsync(new NavigationReader<TContext, TParent>(request, set, parents, edmSet));
    }

    private static void CheckOptions(HttpRequest request, bool single)
    {
        // Option names are matched exactly, as the URI parser matches them, so that none is silently ignored.
        foreach (var name in request.Query.Keys)
        {
            switch (name)
            {
                case "$select":
                    break;
                case "$filter" or "$orderby" when single:
                    throw new ODataTranslationException($"The query option '{name}' applies to collections only.");
                case "$filter" or "$orderby":
                    break;
                case "$top" or "$skip" or "$count":
                    throw new ODataTranslationException($"The query option '{name}' is not supported yet.");
                default:
                    if (name.StartsWith('$'))
                    {
                        throw new ODataTranslationException($"The query option '{name}' is not supported.");
                    }

                    break;
            }
        }
    }

    private static ODataUri ParsedUri<TContext>(ODataRequest<TContext> request)
        where TContext : DbContext
        => new()
        {
            ServiceRoot = request.Parser.ServiceRoot,
            Path = request.Path,
            SelectAndExpand = request.Parser.ParseSelectAndExpand(),
        };

    private static Task NotFoundAsync(HttpContext http, ODataEntitySet set)
        => ODataErrors.WriteAsync(http, StatusCodes.Status404NotFound, "NotFound", $"No visible entity of '{set.Name}' has that key.");

    private static Expression<Func<T, bool>> KeyPredicate<T>(ODataEntitySet<T> set, KeySegment key)
        where T : class
    {
        // One equality per key part, each literal a parameter, as in $filter.
        var parameter = Expression.Parameter(typeof(T), "e");
        Expression? body = null;
        foreach (var (name, value) in key.Keys)
        {
            var access = set.Access(parameter, name)
                ?? throw new InvalidOperationException($"The key property '{name}' of '{set.Name}' has no descriptor.");
            var equal = Expression.Equal(access, set.Literal(name, value));
            body = body is null ? equal : Expression.AndAlso(body, equal);
        }

        return Expression.Lambda<Func<T, bool>>(body ?? throw new InvalidOperationException("The key has no parts."), parameter);
    }

    private static ApiQuery<T> Shape<TContext, T>(ODataRequest<TContext> request, ODataEntitySet<T> set, ApiQuery<T> query)
        where TContext : DbContext
        where T : class
    {
        if (request.Parser.ParseFilter() is { } filter)
        {
            query = query.Where(FilterTranslator.Translate(filter, set, request.Schema, request.Options.MaxFilterNodeCount));
        }

        // The core ends every ordering that picks rows with the entity key, so the key is not added here.
        var then = false;
        for (var clause = request.Parser.ParseOrderBy(); clause is not null; clause = clause.ThenBy)
        {
            query = Order(request.Schema, set, query, clause, then);
            then = true;
        }

        return query;
    }

    private static ApiQuery<T> Order<T>(ODataSchema schema, ODataEntitySet<T> set, ApiQuery<T> query, OrderByClause clause, bool then)
        where T : class
    {
        var descending = clause.Direction == OrderByDirection.Descending;
        switch (clause.Expression)
        {
            case SingleValuePropertyAccessNode { Source: ResourceRangeVariableReferenceNode } property:
                return Sortable(schema, set, property.Property.Name).Order(query, Identity<T>(), property.Property.Name, descending, then);
            case SingleValuePropertyAccessNode { Source: SingleNavigationNode { Source: ResourceRangeVariableReferenceNode } navigation } property
                when schema.IsExposed(set, navigation.NavigationProperty.Name)
                    && set.FindNavigation(navigation.NavigationProperty.Name) is { ReferencePath: { } path } reference
                    && schema.FindSet(reference.TargetType) is { } target:
                return Sortable(schema, target, property.Property.Name).Order(query, path, property.Property.Name, descending, then);
            default:
                throw new ODataTranslationException(
                    "$orderby: only a property, or a property of a single-valued navigation, is supported.");
        }
    }

    private static ODataEntitySet Sortable(ODataSchema schema, ODataEntitySet set, string property)
        => schema.IsExposed(set, property)
            ? set
            : throw new ODataTranslationException($"$orderby: the member '{property}' of {set.Name} is not supported.");

    private static Expression<Func<T, T>> Identity<T>()
        where T : class
        => e => e;

    private static IReadOnlyList<ODataProperty<T>> Selection<TContext, T>(ODataRequest<TContext> request, ODataEntitySet<T> set, IEdmEntityType type)
        where TContext : DbContext
        where T : class
    {
        var exposed = request.Schema.ExposedProperties(set);
        var clause = request.Parser.ParseSelectAndExpand();
        if (clause is null || clause.AllSelected)
        {
            return exposed;
        }

        // The key is always written, whatever is selected.
        var names = new HashSet<string>(type.Key().Select(k => k.Name), StringComparer.Ordinal);
        foreach (var item in clause.SelectedItems)
        {
            switch (item)
            {
                case WildcardSelectItem:
                    return exposed;
                case PathSelectItem { SelectedPath: { Count: 1, FirstSegment: PropertySegment property } }:
                    names.Add(property.Property.Name);
                    break;
                case PathSelectItem path:
                    throw new ODataTranslationException(
                        $"$select: '{path.SelectedPath.FirstSegment.Identifier}' is not supported; only properties can be selected.");
                default:
                    throw new ODataTranslationException($"$select: {item.GetType().Name} is not supported.");
            }
        }

        return [.. exposed.Where(p => names.Contains(p.Name))];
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
        List<ODataPathSegment> segments) : IODataSetVisitor
        where TContext : DbContext
    {
        public Task VisitAsync<[DynamicallyAccessedMembers(Trimming.EntityMembers)] T>(ODataEntitySet<T> set)
            where T : class
            => segments switch
            {
                [EntitySetSegment root] => ReadSetAsync(request, set, root.EntitySet),
                [EntitySetSegment root, KeySegment key] => ReadKeyAsync(request, set, root.EntitySet, key),
                [_, KeySegment key, NavigationPropertySegment navigation] => ReadNavigationAsync(request, set, key, navigation),
                _ => throw new UnreachableException(),
            };
    }

    /// <summary>
    /// Reads a navigation at its target type.
    /// </summary>
    private sealed class NavigationReader<[DynamicallyAccessedMembers(Trimming.ContextMembers)] TContext, TParent>(
        ODataRequest<TContext> request,
        ODataEntitySet<TParent> set,
        ApiQuery<TParent> parents,
        IEdmEntitySetBase edmSet) : IODataNavigationVisitor<TParent>
        where TContext : DbContext
        where TParent : class
    {
        public async Task VisitReferenceAsync<[DynamicallyAccessedMembers(Trimming.EntityMembers)] TChild>(ODataReference<TParent, TChild> reference)
            where TChild : class
        {
            var properties = Selection(request, ChildSet<TChild>(request.Schema), edmSet.EntityType);
            if (!await ParentIsVisibleAsync().ConfigureAwait(false))
            {
                return;
            }

            var result = await parents.Select(reference.Template).FirstOrDefaultAsync(request.Http.RequestAborted).ConfigureAwait(false);
            if (result.Problem is { } problem)
            {
                await ODataErrors.WriteProblemAsync(request.Http, problem).ConfigureAwait(false);
            }
            else if (result.Value is { } item)
            {
                await ResourceWriter.WriteEntityAsync(request.Http, request.Schema, ParsedUri(request), edmSet, properties, item).ConfigureAwait(false);
            }
            else
            {
                // A null reference and a hidden target look the same.
                request.Http.Response.StatusCode = StatusCodes.Status204NoContent;
            }
        }

        public async Task VisitCollectionAsync<[DynamicallyAccessedMembers(Trimming.EntityMembers)] TChild>(ODataCollection<TParent, TChild> collection)
            where TChild : class
        {
            var children = ChildSet<TChild>(request.Schema);
            var properties = Selection(request, children, edmSet.EntityType);
            var query = Shape(request, children, parents.SelectMany(collection.Template));
            if (!await ParentIsVisibleAsync().ConfigureAwait(false))
            {
                return;
            }

            var result = await query.ToListAsync(request.Http.RequestAborted).ConfigureAwait(false);
            if (result.Problem is { } problem)
            {
                await ODataErrors.WriteProblemAsync(request.Http, problem).ConfigureAwait(false);
                return;
            }

            await ResourceWriter.WriteFeedAsync(request.Http, request.Schema, ParsedUri(request), edmSet, properties, result.Value).ConfigureAwait(false);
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
                await NotFoundAsync(request.Http, set).ConfigureAwait(false);
                return false;
            }

            return true;
        }
    }
}
