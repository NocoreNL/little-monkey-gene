namespace LittleMonkeyGene;

/// <summary>
/// A step that runs inside the transaction before an existing entity is updated. It may change the entity or reject the request.
/// </summary>
/// <typeparam name="T">The entity type, or a base type or interface of the entities, the hook applies to.</typeparam>
public interface IBeforeUpdate<T>
    where T : class
{
    /// <summary>
    /// Runs before the update is validated and saved.
    /// </summary>
    /// <param name="item">The entity being written.</param>
    /// <param name="context">The context of the write.</param>
    /// <returns><see cref="HookResult.Continue"/> to proceed, or a rejection.</returns>
    ValueTask<HookResult> BeforeUpdate(T item, WriteContext<T> context);
}
