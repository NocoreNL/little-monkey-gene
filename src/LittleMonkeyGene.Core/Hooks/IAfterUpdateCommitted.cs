namespace LittleMonkeyGene;

/// <summary>
/// A side effect that runs once the update has committed. A failure is logged and does not change the response.
/// </summary>
/// <typeparam name="T">The entity type, or a base type or interface of the entities, the hook applies to.</typeparam>
public interface IAfterUpdateCommitted<T>
    where T : class
{
    /// <summary>
    /// Runs after the transaction has committed.
    /// </summary>
    /// <param name="item">The entity being written.</param>
    /// <param name="context">The context of the write.</param>
    /// <returns>A task that completes when the side effect is done.</returns>
    ValueTask AfterUpdateCommitted(T item, WriteContext<T> context);
}
