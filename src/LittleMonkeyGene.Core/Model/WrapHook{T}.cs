namespace LittleMonkeyGene;

/// <summary>
/// A wrapper around the staging of a write, as the entity's binding stores it. A hook written against a base type of
/// the entity is stored as a delegate that converts what it is given.
/// </summary>
/// <typeparam name="T">The entity type.</typeparam>
/// <param name="item">The entity the write is about.</param>
/// <param name="context">The context of the write.</param>
/// <param name="next">The step the wrapper wraps.</param>
/// <returns>The rejection, or the result of the step the wrapper wraps.</returns>
internal delegate ValueTask<HookResult> WrapHook<T>(T item, WriteContext<T> context, WriteStep next)
    where T : class;
