namespace LittleMonkeyGene;

/// <summary>
/// A wrapper around the staging of a new entity. It may replace how the change is staged, but saving and the transaction stay with the pipeline.
/// </summary>
/// <typeparam name="T">The entity type, or a base type or interface of the entities, the hook applies to.</typeparam>
public interface IAroundInsert<T>
    where T : class
{
    /// <summary>
    /// Wraps the staging of the insert.
    /// </summary>
    /// <param name="item">The entity being written.</param>
    /// <param name="context">The context of the write.</param>
    /// <param name="next">Stages the insert, or invokes the next wrapper.</param>
    /// <returns>The result of <paramref name="next"/>, or a result of its own.</returns>
    ValueTask<HookResult> AroundInsert(T item, WriteContext<T> context, WriteStep next);
}
