namespace LittleMonkeyGene;

/// <summary>
/// One invocation of an operation, as an adapter or the in-process API hands it to the core: the operation, its
/// arguments and, for a bound operation, what it is bound to.
/// </summary>
/// <param name="Operation">The operation to invoke.</param>
/// <param name="Args">The arguments, of the operation's argument type.</param>
internal sealed record OperationCall(OperationBinding Operation, object Args)
{
    /// <summary>
    /// Gets the key of the bound entity, for an operation bound to one entity; for a composite key an
    /// <see cref="object"/> array in key order.
    /// </summary>
    public object? Key { get; init; }

    /// <summary>
    /// Gets the place of the bound entity or set; empty at the root.
    /// </summary>
    public IReadOnlyList<NavigationHop> Path { get; init; } = [];

    /// <summary>
    /// Gets the concurrency token the caller read the bound entity with, or <see langword="null"/> to compare none.
    /// </summary>
    public ConcurrencyToken? Expected { get; init; }

    /// <summary>
    /// Gets the collection an operation bound to an entity set runs on: an <see cref="ApiQuery{T}"/> of the bound
    /// entity type, or <see langword="null"/> for the whole set.
    /// </summary>
    public object? Collection { get; init; }

    /// <summary>
    /// Gets the entity an operation bound to one entity runs on, when the caller addresses it by a query rather than
    /// by <see cref="Key"/>: an <see cref="ApiQuery{T}"/> of the bound entity type that addresses that one entity, such
    /// as the walk of a navigation path with its key. The entity is located through it, every place of its path
    /// filtered, in one query.
    /// </summary>
    public object? Target { get; init; }

    /// <summary>
    /// Gets the problem to answer when <see cref="Target"/> addresses no visible entity, as the caller names what it
    /// addressed; <see langword="null"/> for a <see cref="ProblemKind.NotFound"/> naming the bound set.
    /// </summary>
    public Problem? TargetMissing { get; init; }

    /// <summary>
    /// Gets the largest number of entities a list result may hold; a longer list is a programming mistake.
    /// </summary>
    public int ResultCap { get; init; } = 10_000;

    /// <summary>
    /// Gets what to load of each entity the operation returns, of the operation's result entity type
    /// (<see cref="OperationBinding.ResultEntityType"/>): the entities are then read once, after the body (after the
    /// commit, for an action), projected by it. <see langword="null"/> reads whole entities.
    /// </summary>
    internal EntitySelection? Selection { get; init; }

    /// <summary>
    /// Gets the most elements of every collection <see cref="Selection"/> reaches, as
    /// <see cref="ApiQuery{T}.Project"/> takes it; <see langword="null"/> reads them all.
    /// </summary>
    internal int? CollectionLimit { get; init; }

    /// <summary>
    /// Refuses a call from outside an operation that addresses a nested-only set at the top level: an entity of it by
    /// key, or the whole set. A collection given as <see cref="Collection"/> or an entity given as <see cref="Target"/>
    /// is reached through navigations, and allowed.
    /// </summary>
    /// <param name="model">The hook table.</param>
    /// <returns>The not-found problem the set's own reads answer; <see langword="null"/> when the call is allowed.</returns>
    internal Problem? RefuseTopLevelNestedOnly(ApiModel model)
        => Operation.BoundType is { } bound
            && model.IsNestedOnly(bound)
            && (Operation.Binding == BindingKind.Entity ? Target is null : Collection is null)
                ? new Problem(ProblemKind.NotFound, $"There is no entity set of {bound.Name}.")
                : null;

    /// <summary>
    /// Checks that the call addresses what the operation is bound to in the way its binding needs.
    /// </summary>
    /// <exception cref="ArgumentException">
    /// A collection-bound call gives a path but no collection: the collection at a path is given as
    /// <see cref="Collection"/>, so a path alone would silently address the root set; or a call gives a target to an
    /// operation not bound to one entity, or gives a target together with a key or a path, which could address two
    /// entities; or a call gives a selection for a result that is not an entity or a list of entities, or a selection
    /// of another entity type than the result's, or a negative collection limit.
    /// </exception>
    internal void Validate()
    {
        if (Selection is not null && Operation.Shape is not (ResultShape.Entity or ResultShape.EntityList))
        {
            throw new ArgumentException($"A Selection selects of the entities an operation returns; operation {Operation.Name} returns none.");
        }

        if (Selection is not null && Selection.EntityType != Operation.ResultEntityType)
        {
            throw new ArgumentException(
                $"The selection is of {Selection.EntityType.Name}; operation {Operation.Name} returns {Operation.ResultEntityType!.Name}.");
        }

        if (CollectionLimit is < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(CollectionLimit), CollectionLimit, "The collection limit must not be negative.");
        }

        if (Target is not null && Operation.Binding != BindingKind.Entity)
        {
            throw new ArgumentException($"A Target addresses one entity; operation {Operation.Name} is not bound to an entity.");
        }

        if (Key is not null && Target is not null)
        {
            throw new ArgumentException("An entity-bound call addresses its entity through Key or Target, not both.");
        }

        if (Target is not null && Path.Count > 0)
        {
            throw new ArgumentException("An entity-bound call with a Target takes its path from the Target, not Path.");
        }

        if (Operation.Binding == BindingKind.Collection && Collection is null && Path.Count > 0)
        {
            throw new ArgumentException("A collection-bound call addresses its collection through Collection, not Path.");
        }
    }
}
