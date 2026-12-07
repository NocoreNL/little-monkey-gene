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
    /// Gets the largest number of entities a list result may hold; a longer list is a programming mistake.
    /// </summary>
    public int ResultCap { get; init; } = 10_000;

    /// <summary>
    /// Checks that the call addresses what the operation is bound to in the way its binding needs.
    /// </summary>
    /// <exception cref="ArgumentException">
    /// A collection-bound call gives a path but no collection: the collection at a path is given as
    /// <see cref="Collection"/>, so a path alone would silently address the root set.
    /// </exception>
    internal void Validate()
    {
        if (Operation.Binding == BindingKind.Collection && Collection is null && Path.Count > 0)
        {
            throw new ArgumentException("A collection-bound call addresses its collection through Collection, not Path.");
        }
    }
}
