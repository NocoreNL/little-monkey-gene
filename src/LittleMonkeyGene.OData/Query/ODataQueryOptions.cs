using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.OData.Edm;
using Microsoft.OData.UriParser;

namespace LittleMonkeyGene;

/// <summary>
/// Checks which system query options a read request may carry and works out which properties it selects. Both
/// refuse what the adapter does not support before any operation runs.
/// </summary>
internal static class ODataQueryOptions
{
    /// <summary>
    /// Refuses a query option the request's path does not take, or the adapter does not support.
    /// </summary>
    /// <param name="request">The request.</param>
    /// <param name="single">Whether the path addresses one entity.</param>
    /// <param name="countOnly">Whether the path ends in <c>$count</c>.</param>
    /// <param name="allowFormat">Whether <c>$format</c> is accepted, as on the result of an operation.</param>
    /// <exception cref="ODataRequestException">An option is refused.</exception>
    internal static void Check(HttpRequest request, bool single, bool countOnly, bool allowFormat = false)
    {
        // ODataLib matches system option names case-insensitively ($FILTER filters), so they are matched the same way
        // here, so that none is silently ignored and none the parser applies is refused.
        foreach (var name in request.Query.Keys)
        {
            switch (name.ToLowerInvariant())
            {
                case "$filter" when !single:
                case "$format" when allowFormat:
                    break;
                case "$select" or "$expand" or "$orderby" or "$top" or "$skip" or "$count" when countOnly:
                    throw ODataRequestException.BadRequest($"The query option '{name}' does not apply to $count.");
                case "$select" or "$expand":
                    break;
                case "$filter" or "$orderby" or "$top" or "$skip" or "$count" when single:
                    throw ODataRequestException.BadRequest($"The query option '{name}' applies to collections only.");
                case "$orderby" or "$top" or "$skip" or "$count":
                    break;
                default:
                    if (name.StartsWith('$'))
                    {
                        throw ODataRequestException.BadRequest($"The query option '{name}' is not supported.");
                    }

                    break;
            }
        }
    }

    /// <summary>
    /// Refuses every system query option, for a method that takes none, such as a write.
    /// </summary>
    /// <param name="request">The request.</param>
    /// <param name="method">The request's method, for the message.</param>
    /// <exception cref="ODataRequestException">The request carries a system query option.</exception>
    internal static void RefuseAll(HttpRequest request, string method)
    {
        ArgumentNullException.ThrowIfNull(request);
        foreach (var name in request.Query.Keys)
        {
            if (name.StartsWith('$'))
            {
                throw ODataRequestException.BadRequest($"The query option '{name}' is not supported on {method}.");
            }
        }
    }

    /// <summary>
    /// Works out which properties <c>$select</c> asks for; the key is always among them.
    /// </summary>
    /// <typeparam name="TContext">The database context whose entities the API exposes.</typeparam>
    /// <typeparam name="T">The entity type of the set.</typeparam>
    /// <param name="request">The request.</param>
    /// <param name="set">The set's descriptor.</param>
    /// <param name="type">The entity type in the EDM model.</param>
    /// <returns>The properties to write.</returns>
    /// <exception cref="ODataRequestException">The selection is not supported.</exception>
    internal static IReadOnlyList<ODataProperty<T>> Selection<TContext, T>(ODataRequest<TContext> request, ODataEntitySet<T> set, IEdmEntityType type)
        where TContext : DbContext
        where T : class
        => Selection(request.Schema, set, type, request.Parser.ParseSelectAndExpand());

    /// <summary>
    /// Works out which properties a select and expand clause asks for, at the top level or inside an expansion; the
    /// key is always among them. Expanded navigations, and navigations named in <c>$select</c> that the same clause
    /// expands, select no property: a navigation is written only when it is expanded. A navigation named in
    /// <c>$select</c> without being expanded is refused, as before <c>$expand</c> was supported. The <c>$ref</c> and
    /// <c>$count</c> forms of <c>$expand</c> are left to the expansion, which refuses them in its own words.
    /// </summary>
    /// <typeparam name="T">The entity type of the set.</typeparam>
    /// <param name="schema">The schema of the set.</param>
    /// <param name="set">The set's descriptor.</param>
    /// <param name="type">The entity type in the EDM model.</param>
    /// <param name="clause">The clause, or <see langword="null"/> when the request has none.</param>
    /// <returns>The properties to write.</returns>
    /// <exception cref="ODataRequestException">The selection is not supported.</exception>
    internal static IReadOnlyList<ODataProperty<T>> Selection<T>(ODataSchema schema, ODataEntitySet<T> set, IEdmEntityType type, SelectExpandClause? clause)
        where T : class
    {
        var exposed = schema.ExposedProperties(set);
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
                case ExpandedReferenceSelectItem:
                    break;
                case PathSelectItem { SelectedPath: { Count: 1, FirstSegment: NavigationPropertySegment navigation } } when Expands(clause, navigation.NavigationProperty):
                    break;
                case PathSelectItem { SelectedPath: { Count: 1, FirstSegment: PropertySegment property } }:
                    names.Add(property.Property.Name);
                    break;
                case PathSelectItem path:
                    throw ODataRequestException.BadRequest(
                        $"$select: '{path.SelectedPath.FirstSegment.Identifier}' is not supported; only properties can be selected.");
                default:
                    throw ODataRequestException.BadRequest($"$select: {item.GetType().Name} is not supported.");
            }
        }

        return [.. exposed.Where(p => names.Contains(p.Name))];
    }

    /// <summary>
    /// Tells whether a clause expands a navigation by its name alone, in any form: the <c>$ref</c> and <c>$count</c>
    /// forms count too, so that the expansion refuses them rather than <c>$select</c>. In ODataLib, an expanded
    /// navigation and the <c>$count</c> form both derive from <see cref="ExpandedReferenceSelectItem"/>.
    /// </summary>
    private static bool Expands(SelectExpandClause clause, IEdmNavigationProperty navigation)
        => clause.SelectedItems.OfType<ExpandedReferenceSelectItem>().Any(item =>
            item.PathToNavigationProperty is { Count: 1, FirstSegment: NavigationPropertySegment segment } && segment.NavigationProperty == navigation);
}
