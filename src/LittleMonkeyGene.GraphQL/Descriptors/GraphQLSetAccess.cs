using System.Linq.Expressions;

namespace LittleMonkeyGene;

/// <summary>
/// What the GraphQL adapter does with one of Core's entity sets, seen without its entity type, beyond what the set does
/// itself: the reads of a root list field and the translation of a <c>where</c>. The schema model builds one per entity
/// type, as <see cref="GraphQLSetAccess{T}"/>; the lookup, the mutations and the committed fallback go through the set,
/// <see cref="EntitySet"/>, instead.
/// </summary>
internal abstract class GraphQLSetAccess : IGraphQLListSource
{
    private protected GraphQLSetAccess()
    {
    }

    /// <inheritdoc/>
    Task<ApiResult<IReadOnlyList<object>>> IGraphQLListSource.ListAsync(
        IApiCaller caller,
        LambdaExpression? predicate,
        IReadOnlyList<(EntityProperty Property, bool Descending)> columns,
        int ordered,
        IReadOnlyList<object?>? after,
        EntitySelection selection,
        int take,
        int? collectionLimit,
        CancellationToken cancellationToken)
        => ListAsync(caller, predicate, columns, ordered, after, selection, take, collectionLimit, cancellationToken);

    /// <inheritdoc/>
    Task<ApiResult<int>> IGraphQLListSource.CountAsync(IApiCaller caller, LambdaExpression? predicate, CancellationToken cancellationToken)
        => CountAsync(caller, predicate, cancellationToken);

    /// <summary>
    /// Translates a <c>where</c> argument over the set's entity type, with <see cref="WhereTranslator"/>.
    /// </summary>
    /// <param name="entity">The entity type in the schema model, of the set's entity type.</param>
    /// <param name="where">The argument's value.</param>
    /// <param name="options">The adapter's options, whose limits apply.</param>
    /// <returns>The predicate, an <c>Expression&lt;Func&lt;T, bool&gt;&gt;</c> over the set's entity type.</returns>
    /// <exception cref="GraphQLBadRequestException">The argument is refused.</exception>
    internal abstract LambdaExpression Where(GraphQLSchemaModel.Entity entity, HotChocolate.Language.IValueNode where, GraphQLOptions options);

    /// <summary>
    /// Reads a page of the set as one operation of the caller: at most <paramref name="take"/> entities that match
    /// <paramref name="predicate"/> and come after <paramref name="after"/>, ordered by <paramref name="columns"/> (Core
    /// appends the key), shaped by <paramref name="selection"/>.
    /// </summary>
    /// <param name="caller">The request's caller.</param>
    /// <param name="predicate">The predicate from <see cref="Where"/>, or <see langword="null"/> for every entity.</param>
    /// <param name="columns">
    /// The ordering's columns, properties of the set's entity type from the schema model, ending with the key
    /// properties, each with its direction. Core's guarded ordering orders a column the EF Core model allows to be null
    /// by its null rank first.
    /// </param>
    /// <param name="ordered">How many of the first columns to order by; the rest are the key, which Core appends.</param>
    /// <param name="after">The values of a cursor, one per column, or <see langword="null"/> for the first page.</param>
    /// <param name="selection">What to load of each entity, of the set's entity type, keys and every column included.</param>
    /// <param name="take">The largest number of entities to read.</param>
    /// <param name="collectionLimit">
    /// The most elements the database reads of every nested collection, per parent, in the order of the element's
    /// key; <see langword="null"/> reads them all.
    /// </param>
    /// <param name="cancellationToken">Cancels the operation.</param>
    /// <returns>The entities, or the problem that stopped the operation.</returns>
    /// <exception cref="GraphQLBadRequestException">A cursor value does not fit its column.</exception>
    internal abstract Task<ApiResult<IReadOnlyList<object>>> ListAsync(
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
    /// Counts the entities of the set that match <paramref name="predicate"/> as one operation of the caller.
    /// </summary>
    /// <param name="caller">The request's caller.</param>
    /// <param name="predicate">The predicate from <see cref="Where"/>, or <see langword="null"/> for every entity.</param>
    /// <param name="cancellationToken">Cancels the operation.</param>
    /// <returns>The number of entities, or the problem that stopped the operation.</returns>
    internal abstract Task<ApiResult<int>> CountAsync(IApiCaller caller, LambdaExpression? predicate, CancellationToken cancellationToken);
}
