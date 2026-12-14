using System.Linq.Expressions;

namespace LittleMonkeyGene;

/// <summary>
/// What the GraphQL adapter does with one of Core's entity sets, seen without its entity type: the reads of a root list
/// field, the translation of a <c>where</c>, and the writes of the mutations. The schema model builds one per entity
/// type, as <see cref="GraphQLSetAccess{T}"/>, and every resolver reaches the set through it.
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

    /// <summary>
    /// Reads the entity with a key as one operation of the caller: a <c>Where</c> with one equality per key property,
    /// each value a parameter, shaped by <paramref name="selection"/>.
    /// </summary>
    /// <param name="caller">The request's caller.</param>
    /// <param name="key">The key properties, from the schema model, with their values as Hot Chocolate gives them.</param>
    /// <param name="selection">What to load of the entity, of the set's entity type, keys included.</param>
    /// <param name="collectionLimit">
    /// The most elements the database reads of every nested collection, per parent, in the order of the element's
    /// key; <see langword="null"/> reads them all.
    /// </param>
    /// <param name="cancellationToken">Cancels the operation.</param>
    /// <returns>The entity, <see langword="null"/> when it is missing or hidden, or the problem that stopped the operation.</returns>
    /// <exception cref="GraphQLBadRequestException">A value does not fit its key property.</exception>
    internal abstract Task<ApiResult<object?>> FindAsync(
        IApiCaller caller,
        IReadOnlyList<(EntityProperty Property, object? Value)> key,
        EntitySelection selection,
        int? collectionLimit,
        CancellationToken cancellationToken);

    /// <summary>
    /// Copies entities without their navigations, as a committed action answers the entities it returned when their
    /// selection could not be answered: a new entity per row from the set's <see cref="EntitySet.CreateExpression"/>,
    /// with every property a projection can set copied as a projection sets it, a setter that is not public included,
    /// and the row's concurrency-token values kept. The navigations stay unset, so a reference reads
    /// <see langword="null"/> and a collection reads empty, as on the entities Core reads without a selection. Each row
    /// is rebuilt as the set's entity type, which is enough because a set is exposed as one object type, without
    /// interface or union types.
    /// </summary>
    /// <param name="rows">The entities, of the set's entity type.</param>
    /// <returns>The copies, in the order of <paramref name="rows"/>.</returns>
    /// <exception cref="InvalidOperationException">The set has no constructor call to build entities with.</exception>
    internal abstract IReadOnlyList<object> WithoutNavigations(IReadOnlyList<object> rows);

    /// <summary>
    /// Creates a new entity of the set's entity type with the set's factory and writes the given values to it through
    /// their descriptors; every other property keeps the value the constructor gave it.
    /// </summary>
    /// <param name="values">Insert input properties of the set's entity type, from the schema model, with their values.</param>
    /// <returns>The new entity.</returns>
    /// <exception cref="InvalidOperationException">The set has no factory of new entities.</exception>
    /// <exception cref="GraphQLBadRequestException">A value does not fit its property.</exception>
    internal abstract object CreateItem(IReadOnlyList<(EntityProperty Property, object? Value)> values);

    /// <summary>
    /// Inserts an entity from <see cref="CreateItem"/> as one operation of the caller, so that the insert hooks, the
    /// item-only rule and the core's transaction apply.
    /// </summary>
    /// <param name="caller">The request's caller.</param>
    /// <param name="item">The entity, of the set's entity type.</param>
    /// <param name="cancellationToken">Cancels the operation.</param>
    /// <returns>The inserted entity with its database-generated values, or the problem that stopped the insert.</returns>
    internal abstract Task<ApiResult<object>> InsertAsync(IApiCaller caller, object item, CancellationToken cancellationToken);

    /// <summary>
    /// Updates the entity with a key as one operation of the caller, so that the update hooks, the filters and the
    /// core's transaction apply: each value becomes a change of its property, and every other property keeps its value.
    /// </summary>
    /// <param name="caller">The request's caller.</param>
    /// <param name="key">
    /// The key properties, from the schema model, in the order of <see cref="GraphQLSchemaModel.Entity.Keys"/>, with
    /// their values of the properties' types, as <see cref="MutationInputs.Key"/> gives them.
    /// </param>
    /// <param name="values">
    /// Update input properties of the set's entity type, from the schema model, with their new values as
    /// <see cref="InputLiterals.Read"/> gives them; empty changes nothing, but still runs the update.
    /// </param>
    /// <param name="expected">The concurrency token the caller read the entity with, or <see langword="null"/>.</param>
    /// <param name="cancellationToken">Cancels the operation.</param>
    /// <returns>The updated entity, or the problem that stopped the update.</returns>
    /// <exception cref="GraphQLBadRequestException">A value does not fit its property.</exception>
    internal abstract Task<ApiResult<object>> UpdateAsync(
        IApiCaller caller,
        IReadOnlyList<(EntityProperty Property, object? Value)> key,
        IReadOnlyList<(EntityProperty Property, object? Value)> values,
        ConcurrencyToken? expected,
        CancellationToken cancellationToken);

    /// <summary>
    /// Deletes the entity with a key as one operation of the caller, so that the delete hooks, the filters and the
    /// core's transaction apply.
    /// </summary>
    /// <param name="caller">The request's caller.</param>
    /// <param name="key">
    /// The key properties, from the schema model, in the order of <see cref="GraphQLSchemaModel.Entity.Keys"/>, with
    /// their values of the properties' types, as <see cref="MutationInputs.Key"/> gives them.
    /// </param>
    /// <param name="expected">The concurrency token the caller read the entity with, or <see langword="null"/>.</param>
    /// <param name="cancellationToken">Cancels the operation.</param>
    /// <returns>A success, or the problem that stopped the delete.</returns>
    internal abstract Task<ApiResult> DeleteAsync(
        IApiCaller caller,
        IReadOnlyList<(EntityProperty Property, object? Value)> key,
        ConcurrencyToken? expected,
        CancellationToken cancellationToken);
}
