using System.Diagnostics.CodeAnalysis;
using Microsoft.EntityFrameworkCore;
using Microsoft.OData.Edm;
using Microsoft.OData.UriParser;

namespace LittleMonkeyGene;

/// <summary>
/// Walks a read path from its entity set through its keys and navigations into one <see cref="ODataReadTarget{T}"/>,
/// and has <see cref="ReadHandler.ReadTargetAsync{TContext, T}"/> write it. Each hop closes the entity type of the next
/// place through the descriptor visitors, so that no type is made at run time. The query of each place is chained onto
/// the one before, so each place gets its own filters; each key and each reference not at the end becomes the anchor
/// whose existence decides <c>404</c>. The path before an operation is walked the same way, and its end handed to the
/// operation (<see cref="IODataPathEnd"/>).
/// </summary>
/// <typeparam name="TContext">The database context whose entities the API exposes.</typeparam>
/// <param name="request">The request.</param>
/// <param name="segments">The path's segments, without a trailing <c>$count</c>; the first is an entity set.</param>
/// <param name="countOnly">Whether the path ends in <c>$count</c>.</param>
/// <param name="end">Takes the end of the path instead of the read; <see langword="null"/> to read it.</param>
internal sealed class PathWalker<[DynamicallyAccessedMembers(Trimming.ContextMembers)] TContext>(
    ODataRequest<TContext> request,
    IReadOnlyList<ODataPathSegment> segments,
    bool countOnly,
    IODataPathEnd? end = null) : IODataSetVisitor
    where TContext : DbContext
{
    private readonly ODataRequest<TContext> _request = request;
    private readonly IReadOnlyList<ODataPathSegment> _segments = segments;
    private readonly bool _countOnly = countOnly;
    private readonly IODataPathEnd? _end = end;

    /// <summary>
    /// Starts at the entity set, with the caller's query of its type.
    /// </summary>
    /// <typeparam name="T">The entity type of the set.</typeparam>
    /// <param name="set">The set.</param>
    /// <returns>A task that completes when the response is written.</returns>
    public Task VisitAsync<[DynamicallyAccessedMembers(Trimming.EntityMembers)] T>(ODataEntitySet<T> set)
        where T : class
        => PlaceAsync(set, ((EntitySetSegment)_segments[0]).EntitySet, _request.Caller.Query<T>(), 1, null);

    /// <summary>
    /// Walks the path from its entity set and writes what it addresses.
    /// </summary>
    /// <returns>A task that completes when the response is written.</returns>
    internal Task WalkAsync()
    {
        var root = _segments[0] as EntitySetSegment
            ?? throw new InvalidOperationException($"The path starts with '{_segments[0].Identifier}', not an entity set.");
        var set = _request.Schema.FindSet(root.EntitySet)
            ?? throw new InvalidOperationException($"The entity set '{root.Identifier}' has no descriptor.");
        return set.AcceptAsync(this);
    }

    private static ODataEntitySet<TChild> ChildSet<TChild>(ODataSchema schema)
        where TChild : class
        => schema.FindSet(typeof(TChild)) as ODataEntitySet<TChild>
            ?? throw new InvalidOperationException($"{typeof(TChild).Name} has no entity set.");

    /// <summary>
    /// Goes on from a collection place, an entity set or a collection navigation, at the segment with the given index:
    /// a key narrows it to one entity, which is the anchor unless the path ends there.
    /// </summary>
    private Task PlaceAsync<[DynamicallyAccessedMembers(Trimming.EntityMembers)] T>(
        ODataEntitySet<T> set,
        IEdmEntitySetBase edmSet,
        ApiQuery<T> query,
        int index,
        PathAnchor? anchor)
        where T : class
    {
        if (index == _segments.Count)
        {
            return EndAsync(set, edmSet, query, ODataReadEnd.Collection, null, anchor);
        }

        var key = _segments[index] as KeySegment
            ?? throw ODataRequestException.BadRequest($"The path '{_request.Http.Request.Path}' navigates from a collection; address one entity by key first.");
        query = query.Where(ReadHandler.ByKey(_request.Schema, set, key));
        if (++index == _segments.Count)
        {
            return EndAsync(set, edmSet, query, ODataReadEnd.Key, key, anchor);
        }

        return HopAsync(set, query, index, new PathAnchor(query.AnyAsync, KeyText.NotFound(set.Name, _request.Schema.KeyOf(set, key))));
    }

    /// <summary>
    /// Hops from a single entity, reached by a key or a reference, along the navigation at the given index.
    /// </summary>
    private Task HopAsync<[DynamicallyAccessedMembers(Trimming.EntityMembers)] T>(
        ODataEntitySet<T> set,
        ApiQuery<T> query,
        int index,
        PathAnchor anchor)
        where T : class
    {
        var segment = (NavigationPropertySegment)_segments[index];
        var name = segment.NavigationProperty.Name;
        var navigation = _request.Schema.Navigation(set, name) as ODataNavigation<T>
            ?? throw new InvalidOperationException($"The navigation '{name}' of '{set.Name}' is in the EDM model but has no descriptor.");
        var target = segment.NavigationSource as IEdmEntitySetBase
            ?? throw new InvalidOperationException($"The navigation '{name}' of '{set.Name}' is not bound to an entity set.");
        return navigation.AcceptAsync(new Hop<T>(this, query, target, index + 1, anchor));
    }

    private Task EndAsync<[DynamicallyAccessedMembers(Trimming.EntityMembers)] T>(
        ODataEntitySet<T> set,
        IEdmEntitySetBase edmSet,
        ApiQuery<T> query,
        ODataReadEnd end,
        KeySegment? key,
        PathAnchor? anchor)
        where T : class
    {
        var target = new ODataReadTarget<T>(set, edmSet, query, end, key, anchor, ODataPaths.Navigations(_request.Path));
        return _end is null ? ReadHandler.ReadTargetAsync(_request, target, _countOnly) : _end.EndAsync(target);
    }

    /// <summary>
    /// Hops along a navigation to its target type, the next segment at the given index.
    /// </summary>
    private sealed class Hop<TParent>(
        PathWalker<TContext> walker,
        ApiQuery<TParent> parents,
        IEdmEntitySetBase edmSet,
        int index,
        PathAnchor anchor) : IODataNavigationVisitor<TParent>
        where TParent : class
    {
        public Task VisitReferenceAsync<[DynamicallyAccessedMembers(Trimming.EntityMembers)] TChild>(ODataReference<TParent, TChild> reference)
            where TChild : class
        {
            var child = ChildSet<TChild>(walker._request.Schema);
            var query = parents.Select(reference.Template);
            if (index == walker._segments.Count)
            {
                return walker.EndAsync(child, edmSet, query, ODataReadEnd.Reference, null, anchor);
            }

            // A reference has no key to name, so a hidden or null one names the path up to it, as the client wrote it.
            var notFound = new Problem(
                ProblemKind.NotFound,
                $"The path '{ODataPaths.Text(walker._request.Path, index)}' addresses no visible entity.");
            return walker.HopAsync(child, query, index, new PathAnchor(query.AnyAsync, notFound));
        }

        public Task VisitCollectionAsync<[DynamicallyAccessedMembers(Trimming.EntityMembers)] TChild>(ODataCollection<TParent, TChild> collection)
            where TChild : class
            => walker.PlaceAsync(ChildSet<TChild>(walker._request.Schema), edmSet, parents.SelectMany(collection.Template), index, anchor);
    }
}
