using Microsoft.AspNetCore.Http;
using Microsoft.OData.Edm;
using Microsoft.OData.UriParser;

namespace LittleMonkeyGene;

/// <summary>
/// Works out which properties a read request selects, and refuses a selection the adapter does not support before any
/// operation runs. Which system query options a request may carry is decided by <see cref="QueryOptionRules"/>.
/// </summary>
internal static class ODataQueryOptions
{
    /// <summary>
    /// Works out which properties <c>$select</c> asks for; the key is always among them.
    /// </summary>
    /// <typeparam name="T">The entity type of the set.</typeparam>
    /// <param name="request">The request.</param>
    /// <param name="set">The set's descriptor.</param>
    /// <param name="type">The entity type in the EDM model.</param>
    /// <returns>The properties to write.</returns>
    /// <exception cref="ODataRequestException">The selection is not supported.</exception>
    internal static IReadOnlyList<EntityProperty<T>> Selection<T>(ODataRequest request, EntitySet<T> set, IEdmEntityType type)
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
    internal static IReadOnlyList<EntityProperty<T>> Selection<T>(ODataSchema schema, EntitySet<T> set, IEdmEntityType type, SelectExpandClause? clause)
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
