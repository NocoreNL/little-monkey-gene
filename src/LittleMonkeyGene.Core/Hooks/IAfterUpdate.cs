namespace LittleMonkeyGene;

/// <summary>
/// A step that runs after an update is saved, still inside the transaction. A rejection rolls the transaction back. It must be safe to run twice.
/// </summary>
/// <typeparam name="T">The entity type, or a base type or interface of the entities, the hook applies to.</typeparam>
public interface IAfterUpdate<T>
    where T : class
{
    /// <summary>
    /// Runs after the update is saved and before the transaction commits.
    /// </summary>
    /// <param name="item">The entity being written.</param>
    /// <param name="context">The context of the write.</param>
    /// <returns><see cref="HookResult.Continue"/> to commit, or a rejection to roll back.</returns>
    ValueTask<HookResult> AfterUpdate(T item, WriteContext<T> context);
}
