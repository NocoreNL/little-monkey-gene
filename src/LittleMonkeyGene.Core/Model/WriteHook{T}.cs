namespace LittleMonkeyGene;

/// <summary>
/// A hook of a write that can reject it: a before-step, a validator or an after-step, as the entity's binding stores
/// it. A hook written against a base type of the entity is stored as a delegate that converts what it is given.
/// </summary>
/// <typeparam name="T">The entity type.</typeparam>
/// <param name="item">The entity the write is about.</param>
/// <param name="context">The context of the write.</param>
/// <returns>The rejection, or <see cref="HookResult.Continue"/>.</returns>
internal delegate ValueTask<HookResult> WriteHook<T>(T item, WriteContext<T> context)
    where T : class;
