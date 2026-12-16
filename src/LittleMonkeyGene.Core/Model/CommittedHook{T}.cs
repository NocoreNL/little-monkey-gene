namespace LittleMonkeyGene;

/// <summary>
/// A side effect that runs once a write has committed, as the entity's binding stores it. A hook written against a
/// base type of the entity is stored as a delegate that converts what it is given.
/// </summary>
/// <typeparam name="T">The entity type.</typeparam>
/// <param name="item">The entity that was written.</param>
/// <param name="context">The context of the write.</param>
/// <returns>A task that completes when the hook is done.</returns>
internal delegate ValueTask CommittedHook<T>(T item, WriteContext<T> context)
    where T : class;
