using System.Diagnostics.CodeAnalysis;
using System.Linq.Expressions;

namespace LittleMonkeyGene;

/// <summary>
/// An entity set the GraphQL adapter exposes: its name and the typed access to the entity's properties and
/// navigations. <see cref="GraphQLDescriptorBuilder"/> builds one per set of the context's entity table; the EF Core
/// model decides which of them are used.
/// </summary>
internal abstract class GraphQLEntitySet : IEntitySetDescriptor<IGraphQLProperty, IGraphQLNavigation>, IGraphQLListSource
{
    private protected GraphQLEntitySet(string name)
    {
        ArgumentException.ThrowIfNullOrEmpty(name);
        Name = name;
    }

    /// <inheritdoc/>
    string IEntitySetDescriptor<IGraphQLProperty, IGraphQLNavigation>.Name => Name;

    /// <inheritdoc/>
    Type IEntitySetDescriptor<IGraphQLProperty, IGraphQLNavigation>.ClrType => ClrType;

    /// <summary>
    /// Gets the name of the entity set, from which the GraphQL list field is named.
    /// </summary>
    internal string Name { get; }

    /// <summary>
    /// Gets the CLR type of the set's entities.
    /// </summary>
    internal abstract Type ClrType { get; }

    /// <summary>
    /// Gets the call of the entity type's parameterless constructor, from which projections build entities; without
    /// it the entity type is left out of the GraphQL schema.
    /// </summary>
    internal abstract NewExpression? CreateExpression { get; }

    /// <summary>
    /// Gets a value indicating whether the set has a factory of new, empty entities, which inserts need.
    /// </summary>
    internal abstract bool CanCreateInstance { get; }

    /// <inheritdoc/>
    IGraphQLProperty? IEntitySetDescriptor<IGraphQLProperty, IGraphQLNavigation>.Property(string name) => Property(name);

    /// <inheritdoc/>
    IGraphQLNavigation? IEntitySetDescriptor<IGraphQLProperty, IGraphQLNavigation>.Navigation(string name) => Navigation(name);

    /// <inheritdoc/>
    Task<ApiResult<IReadOnlyList<object>>> IGraphQLListSource.ListAsync(
        IApiCaller caller,
        LambdaExpression? predicate,
        IReadOnlyList<(IGraphQLProperty Property, bool Descending)> columns,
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
    /// Visits the set with its entity type closed.
    /// </summary>
    /// <typeparam name="TResult">The type of what the visit gives.</typeparam>
    /// <param name="visitor">The visitor.</param>
    /// <returns>What the visit gives.</returns>
    internal abstract TResult Accept<TResult>(IGraphQLSetVisitor<TResult> visitor);

    /// <summary>
    /// Finds the descriptor of a property; the schema builder takes it into the schema model, through which everything
    /// else reaches it.
    /// </summary>
    /// <param name="name">The property name.</param>
    /// <returns>The descriptor, or <see langword="null"/> if the property has none.</returns>
    internal abstract IGraphQLProperty? Property(string name);

    /// <summary>
    /// Finds the descriptor of a navigation; the schema builder takes it into the schema model, through which
    /// everything else reaches it.
    /// </summary>
    /// <param name="name">The navigation name.</param>
    /// <returns>The descriptor, or <see langword="null"/> if the navigation has none.</returns>
    internal abstract IGraphQLNavigation? Navigation(string name);

    /// <summary>
    /// Translates a <c>where</c> argument over the set's entity type, with <see cref="WhereTranslator"/>.
    /// </summary>
    /// <param name="entity">The entity type in the schema model, of <see cref="ClrType"/>.</param>
    /// <param name="where">The argument's value.</param>
    /// <param name="options">The adapter's options, whose limits apply.</param>
    /// <returns>The predicate, an <c>Expression&lt;Func&lt;T, bool&gt;&gt;</c> over <see cref="ClrType"/>.</returns>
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
    /// The ordering's columns, properties of <see cref="ClrType"/> from the schema model, ending with the key properties,
    /// each with its direction. Core's guarded ordering orders a column the EF Core model allows to be null by its null
    /// rank first.
    /// </param>
    /// <param name="ordered">How many of the first columns to order by; the rest are the key, which Core appends.</param>
    /// <param name="after">The values of a cursor, one per column, or <see langword="null"/> for the first page.</param>
    /// <param name="selection">What to load of each entity, of <see cref="ClrType"/>, keys and every column included.</param>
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
        IReadOnlyList<(IGraphQLProperty Property, bool Descending)> columns,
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
    /// <param name="selection">What to load of the entity, of <see cref="ClrType"/>, keys included.</param>
    /// <param name="collectionLimit">
    /// The most elements the database reads of every nested collection, per parent, in the order of the element's
    /// key; <see langword="null"/> reads them all.
    /// </param>
    /// <param name="cancellationToken">Cancels the operation.</param>
    /// <returns>The entity, <see langword="null"/> when it is missing or hidden, or the problem that stopped the operation.</returns>
    /// <exception cref="GraphQLBadRequestException">A value does not fit its key property.</exception>
    internal abstract Task<ApiResult<object?>> FindAsync(
        IApiCaller caller,
        IReadOnlyList<(IGraphQLProperty Property, object? Value)> key,
        EntitySelection selection,
        int? collectionLimit,
        CancellationToken cancellationToken);

    /// <summary>
    /// Reads entities an operation returned again by their keys, as one operation of the caller, shaped by
    /// <paramref name="selection"/>, so that their navigations are loaded through the guarded projection as in any
    /// read: one query per chunk of keys, each key a parameter. The rows come back in the order of
    /// <paramref name="items"/>; an entity the filters now hide is left out.
    /// </summary>
    /// <param name="caller">The request's caller.</param>
    /// <param name="key">The key properties of <see cref="ClrType"/>, from the schema model, in key order.</param>
    /// <param name="items">The entities, of <see cref="ClrType"/>.</param>
    /// <param name="selection">What to load of each entity, of <see cref="ClrType"/>, keys included.</param>
    /// <param name="collectionLimit">
    /// The most elements the database reads of every nested collection, per parent, in the order of the element's
    /// key; <see langword="null"/> reads them all.
    /// </param>
    /// <param name="cancellationToken">Cancels the operation.</param>
    /// <returns>The entities as read again, or the problem that stopped the read.</returns>
    internal abstract Task<ApiResult<IReadOnlyList<object>>> ReadAgainAsync(
        IApiCaller caller,
        IReadOnlyList<IGraphQLProperty> key,
        IReadOnlyList<object> items,
        EntitySelection selection,
        int? collectionLimit,
        CancellationToken cancellationToken);

    /// <summary>
    /// Creates a new entity of <see cref="ClrType"/> with the set's factory and writes the given values to it through
    /// their descriptors; every other property keeps the value the constructor gave it.
    /// </summary>
    /// <param name="values">Insert input properties of <see cref="ClrType"/>, from the schema model, with their values.</param>
    /// <returns>The new entity.</returns>
    /// <exception cref="InvalidOperationException">The set has no factory of new entities.</exception>
    /// <exception cref="GraphQLBadRequestException">A value does not fit its property.</exception>
    internal abstract object CreateItem(IReadOnlyList<(IGraphQLProperty Property, object? Value)> values);

    /// <summary>
    /// Inserts an entity from <see cref="CreateItem"/> as one operation of the caller, so that the insert hooks, the
    /// item-only rule and the core's transaction apply.
    /// </summary>
    /// <param name="caller">The request's caller.</param>
    /// <param name="item">The entity, of <see cref="ClrType"/>.</param>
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
    /// Update input properties of <see cref="ClrType"/>, from the schema model, with their new values as
    /// <see cref="InputLiterals.Read"/> gives them; empty changes nothing, but still runs the update.
    /// </param>
    /// <param name="expected">The concurrency token the caller read the entity with, or <see langword="null"/>.</param>
    /// <param name="cancellationToken">Cancels the operation.</param>
    /// <returns>The updated entity, or the problem that stopped the update.</returns>
    /// <exception cref="GraphQLBadRequestException">A value does not fit its property.</exception>
    internal abstract Task<ApiResult<object>> UpdateAsync(
        IApiCaller caller,
        IReadOnlyList<(IGraphQLProperty Property, object? Value)> key,
        IReadOnlyList<(IGraphQLProperty Property, object? Value)> values,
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
        IReadOnlyList<(IGraphQLProperty Property, object? Value)> key,
        ConcurrencyToken? expected,
        CancellationToken cancellationToken);
}
