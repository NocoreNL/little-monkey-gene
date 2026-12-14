using System.Linq.Expressions;

namespace LittleMonkeyGene;

/// <summary>
/// An entity set both adapters expose: its name, how its entities are created, and the typed access to the entity's
/// properties and navigations. Without its entity type, the set also creates, inserts, updates, deletes, finds and
/// copies its entities through <see cref="IApiCaller"/>, so that an adapter need not close the type for a write.
/// <see cref="EntitySets"/> builds one per set of the context's entity table, with the protocol of the adapter it is
/// built for; the EF Core model decides which of them are used.
/// </summary>
internal abstract class EntitySet : IEntitySetDescriptor<EntityProperty, EntityNavigation>
{
    private protected EntitySet(string name)
    {
        ArgumentException.ThrowIfNullOrEmpty(name);
        Name = name;
    }

    /// <inheritdoc/>
    string IEntitySetDescriptor<EntityProperty, EntityNavigation>.Name => Name;

    /// <inheritdoc/>
    Type IEntitySetDescriptor<EntityProperty, EntityNavigation>.ClrType => ClrType;

    /// <summary>
    /// Gets the name of the entity set, as it appears in URLs and from which the GraphQL list field is named.
    /// </summary>
    internal string Name { get; }

    /// <summary>
    /// Gets the CLR type of the set's entities.
    /// </summary>
    internal abstract Type ClrType { get; }

    /// <summary>
    /// Gets the parameterless constructor call that creates an entity, from which a projection builds the entities it
    /// reads; <see langword="null"/> if the set has no expression, or its expression is not a parameterless
    /// <c>new T()</c>. Without it, entities of the set cannot be projected.
    /// </summary>
    internal abstract NewExpression? CreateExpression { get; }

    /// <summary>
    /// Gets a value indicating whether an insert can create an entity of the set: the set has a factory of new, empty
    /// entities.
    /// </summary>
    internal abstract bool CanCreate { get; }

    /// <inheritdoc/>
    EntityProperty? IEntitySetDescriptor<EntityProperty, EntityNavigation>.Property(string name) => Descriptor(name);

    /// <inheritdoc/>
    EntityNavigation? IEntitySetDescriptor<EntityProperty, EntityNavigation>.Navigation(string name) => NavigationDescriptor(name);

    /// <summary>
    /// Finds the descriptor of a property, seen without the entity type: every property of the entry has one, whether
    /// the adapter exposes it or not.
    /// </summary>
    /// <param name="name">The property name, as the EF Core model names it.</param>
    /// <returns>The descriptor, or <see langword="null"/> if the entry has no such property.</returns>
    internal abstract EntityProperty? Descriptor(string name);

    /// <summary>
    /// Finds the descriptor of a navigation, seen without the entity types: every navigation of the entry has one,
    /// whether the adapter exposes it or not.
    /// </summary>
    /// <param name="name">The navigation name, as the EF Core model names it.</param>
    /// <returns>The descriptor, or <see langword="null"/> if the entry has no such navigation.</returns>
    internal abstract EntityNavigation? NavigationDescriptor(string name);

    /// <summary>
    /// Decides whether a projection can read entities of the set, as the projection's translator decides it: the set
    /// has a parameterless constructor call to build them with, and every key property a setter to project into.
    /// </summary>
    /// <param name="keys">The names of the key properties.</param>
    /// <returns>Whether entities of the set can be projected.</returns>
    internal abstract bool CanProject(IEnumerable<string> keys);

    /// <summary>
    /// Creates a new entity with the set's factory and writes the given values to it through their descriptors, each
    /// converted with <see cref="EntityProperty.ClrValue"/>; every other property keeps the value the factory gave it.
    /// </summary>
    /// <param name="values">Properties of the set's entity type with their values, as the adapter's reader gives them.</param>
    /// <returns>The new entity.</returns>
    /// <exception cref="InvalidOperationException">The set has no factory of new entities.</exception>
    /// <exception cref="ArgumentException">A property is not of the set's entity type.</exception>
    /// <remarks>A value that does not fit its property throws the protocol's <see cref="AdapterProtocol.BadValue"/>.</remarks>
    internal abstract object CreateItem(IReadOnlyList<(EntityProperty Property, object? Value)> values);

    /// <summary>
    /// Inserts an entity from <see cref="CreateItem"/> as one operation of the caller, so that the insert hooks, the
    /// item-only rule and the core's transaction apply.
    /// </summary>
    /// <param name="caller">The request's caller.</param>
    /// <param name="item">The entity, of the set's entity type.</param>
    /// <param name="cancellationToken">Cancels the operation.</param>
    /// <returns>The inserted entity with its database-generated values, or the problem that stopped the insert.</returns>
    /// <exception cref="ArgumentException"><paramref name="item"/> is not of the set's entity type.</exception>
    internal abstract Task<ApiResult<object>> InsertAsync(IApiCaller caller, object item, CancellationToken cancellationToken);

    /// <summary>
    /// Updates the entity with a key as one operation of the caller, so that the update hooks, the filters and the
    /// core's transaction apply: each change sets its path, and every other property keeps its value. An empty list
    /// changes nothing, but still runs the update, so that the hooks, the filters and the token check apply.
    /// </summary>
    /// <param name="caller">The request's caller.</param>
    /// <param name="key">The key as the core takes it, from <see cref="EntityKeys.Pack"/>.</param>
    /// <param name="changes">The changes, each value already of its property's type.</param>
    /// <param name="expected">The concurrency token the caller read the entity with, or <see langword="null"/>.</param>
    /// <param name="cancellationToken">Cancels the operation.</param>
    /// <returns>The updated entity with its concurrency token, or the problem that stopped the update.</returns>
    internal abstract Task<ApiResult<Versioned<object>>> UpdateAsync(
        IApiCaller caller,
        object key,
        IReadOnlyList<PropertyChange> changes,
        ConcurrencyToken? expected,
        CancellationToken cancellationToken);

    /// <summary>
    /// Deletes the entity with a key as one operation of the caller, so that the delete hooks, the filters and the
    /// core's transaction apply.
    /// </summary>
    /// <param name="caller">The request's caller.</param>
    /// <param name="key">The key as the core takes it, from <see cref="EntityKeys.Pack"/>.</param>
    /// <param name="expected">The concurrency token the caller read the entity with, or <see langword="null"/>.</param>
    /// <param name="cancellationToken">Cancels the operation.</param>
    /// <returns>A success, or the problem that stopped the delete.</returns>
    internal abstract Task<ApiResult> DeleteAsync(IApiCaller caller, object key, ConcurrencyToken? expected, CancellationToken cancellationToken);

    /// <summary>
    /// Reads the entity with a key as one operation of the caller: a <c>Where</c> with one equality per key property,
    /// each value a parameter, shaped by <paramref name="selection"/>.
    /// </summary>
    /// <param name="caller">The request's caller.</param>
    /// <param name="key">The key properties of the set's entity type, with their values as the adapter's reader gives them.</param>
    /// <param name="selection">What to load of the entity, of the set's entity type, keys included.</param>
    /// <param name="collectionLimit">
    /// The most elements the database reads of every nested collection, per parent, in the order of the element's
    /// key; <see langword="null"/> reads them all.
    /// </param>
    /// <param name="cancellationToken">Cancels the operation.</param>
    /// <returns>The entity, <see langword="null"/> when it is missing or hidden, or the problem that stopped the operation.</returns>
    /// <exception cref="ArgumentException">A key property is not of the set's entity type.</exception>
    /// <remarks>A value that does not fit its key property throws the protocol's <see cref="AdapterProtocol.BadValue"/>.</remarks>
    internal abstract Task<ApiResult<object?>> FindAsync(
        IApiCaller caller,
        IReadOnlyList<(EntityProperty Property, object? Value)> key,
        EntitySelection selection,
        int? collectionLimit,
        CancellationToken cancellationToken);

    /// <summary>
    /// Copies entities without their navigations, as an adapter answers entities whose navigations it cannot answer: a
    /// new entity per row from <see cref="CreateExpression"/>, with every property a projection can set copied as a
    /// projection sets it, a setter that is not public included, and the row's concurrency-token values kept. The
    /// navigations stay unset, so a reference reads <see langword="null"/> and a collection reads empty, as on the
    /// entities Core reads without a selection. Each row is rebuilt as the set's entity type, not as its own derived
    /// type.
    /// </summary>
    /// <param name="rows">The entities, of the set's entity type.</param>
    /// <returns>The copies, in the order of <paramref name="rows"/>.</returns>
    /// <exception cref="InvalidOperationException">The set has no constructor call to build entities with.</exception>
    /// <exception cref="ArgumentException">A row is not of the set's entity type.</exception>
    internal abstract IReadOnlyList<object> WithoutNavigations(IReadOnlyList<object> rows);

    /// <summary>
    /// Calls the visitor with this set at its entity type and gives its result.
    /// </summary>
    /// <typeparam name="TResult">The type of the visitor's result.</typeparam>
    /// <param name="visitor">The visitor.</param>
    /// <returns>The visitor's result.</returns>
    internal abstract TResult Accept<TResult>(IEntitySetVisitor<TResult> visitor);
}
