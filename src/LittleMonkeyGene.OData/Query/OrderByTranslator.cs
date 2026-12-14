using System.Diagnostics.CodeAnalysis;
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
    internal static ApiQuery<T> Apply<[DynamicallyAccessedMembers(Trimming.EntityMembers)] T>(ODataSchema schema, EntitySet<T> set, ApiQuery<T> query, OrderByClause clause)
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
    internal static IReadOnlyList<NavigationOrdering> Keys<[DynamicallyAccessedMembers(Trimming.EntityMembers)] T>(ODataSchema schema, EntitySet<T> set, OrderByClause clause)
        where T : class
    {
        var keys = new List<NavigationOrdering>();
        for (var current = clause; current is not null; current = current.ThenBy)
        {
            keys.Add(Key(schema, set, current));
        }

        return keys;
    }

    private static NavigationOrdering Key<[DynamicallyAccessedMembers(Trimming.EntityMembers)] T>(ODataSchema schema, EntitySet<T> set, OrderByClause clause)
        where T : class
    {
        var (sortable, path, property) = Term(schema, set, clause, clause.RangeVariable);
        return OrderingKey<T>(sortable, path, property, clause.Direction == OrderByDirection.Descending);
    }

    private static ApiQuery<T> Order<[DynamicallyAccessedMembers(Trimming.EntityMembers)] T>(ODataSchema schema, EntitySet<T> set, ApiQuery<T> query, OrderByClause clause, bool then)
        where T : class
    {
        var (sortable, path, property) = Term(schema, set, clause, nestedVariable: null);
        return Order(sortable, query, path, property, clause.Direction == OrderByDirection.Descending, then);
    }

    /// <summary>
    /// Adds an ordering on a property of a set's entity type to a query of <typeparamref name="TRoot"/>.
    /// </summary>
    /// <typeparam name="TRoot">The entity type of the query.</typeparam>
    /// <param name="set">The set whose entity type declares the property.</param>
    /// <param name="query">The query.</param>
    /// <param name="path">Leads from <typeparamref name="TRoot"/> to the set's entity type: the identity, or a single-valued navigation.</param>
    /// <param name="property">The name of the property.</param>
    /// <param name="descending">Whether the ordering is descending.</param>
    /// <param name="then">Whether the ordering follows another one.</param>
    /// <returns>The ordered query.</returns>
    /// <exception cref="ODataRequestException">The property has no descriptor.</exception>
    private static ApiQuery<TRoot> Order<TRoot>(EntitySet set, ApiQuery<TRoot> query, LambdaExpression path, string property, bool descending, bool then)
        where TRoot : class
    {
        var descriptor = Sortable(set, property);
        return descriptor.Order(query, path, descending, then);
    }

    /// <summary>
    /// Makes the ordering key for a property of a set's entity type, for a query of <typeparamref name="TRoot"/>.
    /// </summary>
    /// <typeparam name="TRoot">The entity type that is ordered.</typeparam>
    /// <param name="set">The set whose entity type declares the property.</param>
    /// <param name="path">Leads from <typeparamref name="TRoot"/> to the set's entity type: the identity, or a single-valued navigation.</param>
    /// <param name="property">The name of the property.</param>
    /// <param name="descending">Whether the ordering is descending.</param>
    /// <returns>The key.</returns>
    /// <exception cref="ODataRequestException">The property has no descriptor.</exception>
    private static NavigationOrdering OrderingKey<TRoot>(EntitySet set, LambdaExpression path, string property, bool descending)
        where TRoot : class
    {
        var descriptor = Sortable(set, property);
        return descriptor.OrderingKey<TRoot>(path, descending);
    }

    /// <summary>
    /// Reads what a clause orders by: the set whose property it is, the path from the entity to that set, and the
    /// property's name.
    /// </summary>
    /// <param name="schema">The schema the request was parsed against.</param>
    /// <param name="set">The set's descriptor.</param>
    /// <param name="clause">The clause.</param>
    /// <param name="nestedVariable">
    /// The implicit variable of a nested <c>$orderby</c>, or <see langword="null"/> for a top-level one. A nested
    /// clause may name its entity by that variable or by <c>$this</c>; ODataLib binds the request's outer <c>$it</c> to
    /// another variable of the same name, told apart by identity, which is refused.
    /// </param>
    private static (EntitySet Set, LambdaExpression Path, string Property) Term<[DynamicallyAccessedMembers(Trimming.EntityMembers)] T>(
        ODataSchema schema,
        EntitySet<T> set,
        OrderByClause clause,
        RangeVariable? nestedVariable)
        where T : class
    {
        switch (clause.Expression)
        {
            case SingleValuePropertyAccessNode { Source: ResourceRangeVariableReferenceNode variable } property:
                InScope(variable.RangeVariable, nestedVariable);
                return (Sortable(schema, set, property.Property.Name), EntitySet<T>.Identity, property.Property.Name);
            case SingleValuePropertyAccessNode { Source: SingleNavigationNode { Source: ResourceRangeVariableReferenceNode variable } navigation } property:
                InScope(variable.RangeVariable, nestedVariable);
                if (schema.Navigation(set, navigation.NavigationProperty.Name) is EntityNavigation<T> { ReferencePath: { } path } reference
                    && schema.FindSet(reference.TargetType) is { } target)
                {
                    return (Sortable(schema, target, property.Property.Name), path, property.Property.Name);
                }

                break;
        }

        throw ODataRequestException.BadRequest(
            "$orderby: only a property, or a property of a single-valued navigation, is supported.");
    }

    private static void InScope(RangeVariable variable, RangeVariable? nestedVariable)
    {
        if (nestedVariable is not null
            && !ReferenceEquals(variable, nestedVariable)
            && !string.Equals(variable.Name, "$this", StringComparison.Ordinal))
        {
            throw ODataRequestException.BadRequest(
                "$expand: $it in a nested $orderby is the entity the request started from, which is not supported; use $this, or a property name without a prefix, for the expanded entity.");
        }
    }

    private static EntitySet Sortable(ODataSchema schema, EntitySet set, string property)
        => schema.IsExposed(set, property)
            ? set
            : throw ODataRequestException.BadRequest($"$orderby: the member '{property}' of {set.Name} is not supported.");

    private static EntityProperty Sortable(EntitySet set, string property)
        => set.Descriptor(property)
            ?? throw ODataRequestException.BadRequest($"$orderby: '{property}' is not a property of {set.ClrType.Name}.");
}
