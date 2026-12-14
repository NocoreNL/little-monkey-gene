using System.Linq.Expressions;

namespace LittleMonkeyGene;

/// <summary>
/// What a root list field reads its pages and its count from: an entity set (through <see cref="GraphQLSetAccess"/>),
/// or the query of a composable function over one (<see cref="GraphQLComposedSet{T}"/>), so that both page, filter
/// and order the same way.
/// </summary>
internal interface IGraphQLListSource
{
    /// <summary>
    /// Reads a page as one operation of the caller, as <see cref="GraphQLSetAccess.ListAsync"/> describes.
    /// </summary>
    /// <param name="caller">The request's caller.</param>
    /// <param name="predicate">The predicate of <c>where</c>, or <see langword="null"/> for every entity.</param>
    /// <param name="columns">The ordering's columns, ending with the key properties, each with its direction.</param>
    /// <param name="ordered">How many of the first columns to order by; the rest are the key, which Core appends.</param>
    /// <param name="after">The values of a cursor, one per column, or <see langword="null"/> for the first page.</param>
    /// <param name="selection">What to load of each entity.</param>
    /// <param name="take">The largest number of entities to read.</param>
    /// <param name="collectionLimit">The most elements the database reads of every nested collection, or <see langword="null"/>.</param>
    /// <param name="cancellationToken">Cancels the operation.</param>
    /// <returns>The entities, or the problem that stopped the operation.</returns>
    Task<ApiResult<IReadOnlyList<object>>> ListAsync(
        IApiCaller caller,
        LambdaExpression? predicate,
        IReadOnlyList<(EntityProperty Property, bool Descending)> columns,
        int ordered,
        IReadOnlyList<object?>? after,
        EntitySelection selection,
        int take,
        int? collectionLimit,
        CancellationToken cancellationToken);

    /// <summary>
    /// Counts the entities that match <paramref name="predicate"/> as one operation of the caller.
    /// </summary>
    /// <param name="caller">The request's caller.</param>
    /// <param name="predicate">The predicate of <c>where</c>, or <see langword="null"/> for every entity.</param>
    /// <param name="cancellationToken">Cancels the operation.</param>
    /// <returns>The number of entities, or the problem that stopped the operation.</returns>
    Task<ApiResult<int>> CountAsync(IApiCaller caller, LambdaExpression? predicate, CancellationToken cancellationToken);
}
