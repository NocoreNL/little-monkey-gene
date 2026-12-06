using System.Diagnostics.CodeAnalysis;
using Microsoft.OData.Edm;
using Microsoft.OData.UriParser;

namespace LittleMonkeyGene;

/// <summary>
/// What the end of a read path addresses.
/// </summary>
internal enum ODataReadEnd
{
    /// <summary>
    /// A collection: an entity set, or a collection navigation.
    /// </summary>
    Collection,

    /// <summary>
    /// One entity by key, of an entity set or of a collection navigation.
    /// </summary>
    Key,

    /// <summary>
    /// A navigation to a single entity.
    /// </summary>
    Reference,
}

/// <summary>
/// What a read path addresses, at the entity type of its end: the query through every hop and key, each place with its
/// own filters, and the existence check that decides <c>404</c>.
/// </summary>
/// <typeparam name="T">The entity type at the end of the path.</typeparam>
/// <param name="Set">The descriptor of the entity type at the end.</param>
/// <param name="EdmSet">The EDM set the end is bound to.</param>
/// <param name="Query">
/// The query through every hop and every key, the end's key included, each place with its own filters; without
/// <c>$filter</c>, <c>$orderby</c> or paging.
/// </param>
/// <param name="End">What the end addresses.</param>
/// <param name="Key">The end's key when <paramref name="End"/> is <see cref="ODataReadEnd.Key"/>.</param>
/// <param name="Anchor">The existence check of the deepest single entity before the end; <see langword="null"/> for a set and for a set by key.</param>
/// <param name="Navigations">The number of navigation segments in the request path.</param>
internal sealed record ODataReadTarget<[DynamicallyAccessedMembers(Trimming.EntityMembers)] T>(
    ODataEntitySet<T> Set,
    IEdmEntitySetBase EdmSet,
    ApiQuery<T> Query,
    ODataReadEnd End,
    KeySegment? Key,
    PathAnchor? Anchor,
    int Navigations)
    where T : class;
