using System.Linq.Expressions;
using Microsoft.OData.UriParser;

namespace LittleMonkeyGene;

/// <summary>
/// Turns a parsed <c>$orderby</c> into <see cref="ApiQuery{T}"/> steps: one per clause, each on a property of the set
/// or of a single-valued navigation. Anything else is refused with an <see cref="ODataRequestException"/>.
/// </summary>
internal static class OrderByTranslator
{
    /// <summary>
    /// Adds the ordering of a <c>$orderby</c> to a query.
    /// </summary>
    /// <typeparam name="T">The entity type of the set.</typeparam>
    /// <param name="schema">The schema the request was parsed against.</param>
    /// <param name="set">The set's descriptor.</param>
    /// <param name="query">The query to order.</param>
    /// <param name="clause">The first clause; the ones after it follow through <see cref="OrderByClause.ThenBy"/>.</param>
    /// <returns>The ordered query.</returns>
    /// <exception cref="ODataRequestException">A clause orders by something that is not supported.</exception>
    internal static ApiQuery<T> Apply<T>(ODataSchema schema, ODataEntitySet<T> set, ApiQuery<T> query, OrderByClause clause)
        where T : class
    {
        // The core ends every ordering that picks rows with the entity key, so the key is not added here.
        var then = false;
        for (var current = clause; current is not null; current = current.ThenBy)
        {
            query = Order(schema, set, query, current, then);
            then = true;
        }

        return query;
    }

    /// <summary>
    /// Makes the ordering keys of a <c>$orderby</c> for Core's guarded ordering of an expanded collection.
    /// </summary>
    /// <typeparam name="T">The entity type of the set.</typeparam>
    /// <param name="schema">The schema the request was parsed against.</param>
    /// <param name="set">The set's descriptor.</param>
    /// <param name="clause">The first clause; the ones after it follow through <see cref="OrderByClause.ThenBy"/>.</param>
    /// <returns>The keys, in the order the clauses gave them.</returns>
    /// <exception cref="ODataRequestException">A clause orders by something that is not supported.</exception>
    internal static IReadOnlyList<NavigationOrdering> Keys<T>(ODataSchema schema, ODataEntitySet<T> set, OrderByClause clause)
        where T : class
    {
        var keys = new List<NavigationOrdering>();
        for (var current = clause; current is not null; current = current.ThenBy)
        {
            keys.Add(Key(schema, set, current));
        }

        return keys;
    }

    private static NavigationOrdering Key<T>(ODataSchema schema, ODataEntitySet<T> set, OrderByClause clause)
        where T : class
    {
        var descending = clause.Direction == OrderByDirection.Descending;
        switch (clause.Expression)
        {
            case SingleValuePropertyAccessNode { Source: ResourceRangeVariableReferenceNode } property:
                return Sortable(schema, set, property.Property.Name).OrderingKey<T>(Identity<T>(), property.Property.Name, descending);
            case SingleValuePropertyAccessNode { Source: SingleNavigationNode { Source: ResourceRangeVariableReferenceNode } navigation } property
                when schema.Navigation(set, navigation.NavigationProperty.Name) is ODataNavigation<T> { ReferencePath: { } path } reference
                    && schema.FindSet(reference.TargetType) is { } target:
                return Sortable(schema, target, property.Property.Name).OrderingKey<T>(path, property.Property.Name, descending);
            default:
                throw ODataRequestException.BadRequest(
                    "$orderby: only a property, or a property of a single-valued navigation, is supported.");
        }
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
                when schema.Navigation(set, navigation.NavigationProperty.Name) is ODataNavigation<T> { ReferencePath: { } path } reference
                    && schema.FindSet(reference.TargetType) is { } target:
                return Sortable(schema, target, property.Property.Name).Order(query, path, property.Property.Name, descending, then);
            default:
                throw ODataRequestException.BadRequest(
                    "$orderby: only a property, or a property of a single-valued navigation, is supported.");
        }
    }

    private static ODataEntitySet Sortable(ODataSchema schema, ODataEntitySet set, string property)
        => schema.IsExposed(set, property)
            ? set
            : throw ODataRequestException.BadRequest($"$orderby: the member '{property}' of {set.Name} is not supported.");

    private static Expression<Func<T, T>> Identity<T>()
        where T : class
        => e => e;
}
