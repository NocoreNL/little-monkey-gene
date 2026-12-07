namespace LittleMonkeyGene;

/// <summary>
/// An operation without a bound entity that may write, in one unit of work.
/// </summary>
/// <typeparam name="TArgs">The type of the arguments.</typeparam>
/// <typeparam name="TResult">The type of the result.</typeparam>
public interface IAction<TArgs, TResult>
{
    /// <summary>
    /// Runs the action.
    /// </summary>
    /// <param name="args">The arguments.</param>
    /// <param name="context">The context of the invocation.</param>
    /// <param name="cancellationToken">Signals cancellation of the invocation.</param>
    /// <returns>The result, or the problem that stopped the action.</returns>
    ValueTask<ApiResult<TResult>> InvokeAsync(TArgs args, ActionContext context, CancellationToken cancellationToken);
}

/// <summary>
/// An action bound to one entity.
/// </summary>
/// <typeparam name="TEntity">The bound entity type.</typeparam>
/// <typeparam name="TArgs">The type of the arguments.</typeparam>
/// <typeparam name="TResult">The type of the result.</typeparam>
public interface IBoundAction<TEntity, TArgs, TResult>
    where TEntity : class
{
    /// <summary>
    /// Runs the action.
    /// </summary>
    /// <param name="entity">The entity the action is bound to.</param>
    /// <param name="args">The arguments.</param>
    /// <param name="context">The context of the invocation.</param>
    /// <param name="cancellationToken">Signals cancellation of the invocation.</param>
    /// <returns>The result, or the problem that stopped the action.</returns>
    ValueTask<ApiResult<TResult>> InvokeAsync(TEntity entity, TArgs args, ActionContext context, CancellationToken cancellationToken);
}

/// <summary>
/// An action bound to an entity set.
/// </summary>
/// <typeparam name="TEntity">The entity type of the set.</typeparam>
/// <typeparam name="TArgs">The type of the arguments.</typeparam>
/// <typeparam name="TResult">The type of the result.</typeparam>
public interface ICollectionAction<TEntity, TArgs, TResult>
    where TEntity : class
{
    /// <summary>
    /// Runs the action.
    /// </summary>
    /// <param name="entities">The entities of the set that the caller may read.</param>
    /// <param name="args">The arguments.</param>
    /// <param name="context">The context of the invocation.</param>
    /// <param name="cancellationToken">Signals cancellation of the invocation.</param>
    /// <returns>The result, or the problem that stopped the action.</returns>
    ValueTask<ApiResult<TResult>> InvokeAsync(IQueryable<TEntity> entities, TArgs args, ActionContext context, CancellationToken cancellationToken);
}
