namespace LittleMonkeyGene;

/// <summary>
/// A step that runs after a new entity is saved, still inside the transaction. A rejection rolls the transaction back. It must be safe to run twice.
/// </summary>
/// <typeparam name="T">The entity type, or a base type or interface of the entities, the hook applies to.</typeparam>
public interface IAfterInsert<T>
    where T : class
{
    /// <summary>
    /// Runs after the entity is saved and before the transaction commits.
    /// </summary>
    /// <param name="item">The entity being written.</param>
    /// <param name="context">The context of the write.</param>
    /// <returns><see cref="HookResult.Continue"/> to commit, or a rejection to roll back.</returns>
    ValueTask<HookResult> AfterInsert(T item, WriteContext<T> context);
}
