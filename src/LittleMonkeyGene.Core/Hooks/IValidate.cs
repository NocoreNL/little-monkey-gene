namespace LittleMonkeyGene;

/// <summary>
/// A step that checks an entity after all before-steps have run, so it sees the final values.
/// </summary>
/// <typeparam name="T">The entity type, or a base type or interface of the entities, the hook applies to.</typeparam>
public interface IValidate<T>
    where T : class
{
    /// <summary>
    /// Validates the entity that is about to be saved.
    /// </summary>
    /// <param name="item">The entity being written.</param>
    /// <param name="context">The context of the write.</param>
    /// <returns><see cref="HookResult.Continue"/> when valid, or a rejection.</returns>
    ValueTask<HookResult> Validate(T item, WriteContext<T> context);
}
