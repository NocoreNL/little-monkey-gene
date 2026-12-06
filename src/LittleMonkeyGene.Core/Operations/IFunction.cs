namespace LittleMonkeyGene;

/// <summary>
/// An operation without a bound entity that reads and computes synchronously, and never writes.
/// </summary>
/// <typeparam name="TArgs">The type of the arguments.</typeparam>
/// <typeparam name="TResult">The type of the result.</typeparam>
public interface IFunction<TArgs, TResult>
{
    /// <summary>
    /// Runs the function.
    /// </summary>
    /// <param name="args">The arguments.</param>
    /// <param name="context">The context of the invocation.</param>
    /// <returns>The result.</returns>
    TResult Invoke(TArgs args, FunctionContext context);
}

/// <summary>
/// An operation without a bound entity that reads and computes asynchronously, and never writes.
/// </summary>
/// <typeparam name="TArgs">The type of the arguments.</typeparam>
/// <typeparam name="TResult">The type of the result.</typeparam>
public interface IAsyncFunction<TArgs, TResult>
{
    /// <summary>
    /// Runs the function.
    /// </summary>
    /// <param name="args">The arguments.</param>
    /// <param name="context">The context of the invocation.</param>
    /// <param name="cancellationToken">Signals cancellation of the invocation.</param>
    /// <returns>The result.</returns>
    ValueTask<TResult> InvokeAsync(TArgs args, FunctionContext context, CancellationToken cancellationToken);
}

/// <summary>
/// A function bound to one entity, synchronous.
/// </summary>
/// <typeparam name="TEntity">The bound entity type.</typeparam>
/// <typeparam name="TArgs">The type of the arguments.</typeparam>
/// <typeparam name="TResult">The type of the result.</typeparam>
public interface IBoundFunction<TEntity, TArgs, TResult>
    where TEntity : class
{
    /// <summary>
    /// Runs the function.
    /// </summary>
    /// <param name="entity">The entity the function is bound to.</param>
    /// <param name="args">The arguments.</param>
    /// <param name="context">The context of the invocation.</param>
    /// <returns>The result.</returns>
    TResult Invoke(TEntity entity, TArgs args, FunctionContext context);
}

/// <summary>
/// A function bound to one entity, asynchronous.
/// </summary>
/// <typeparam name="TEntity">The bound entity type.</typeparam>
/// <typeparam name="TArgs">The type of the arguments.</typeparam>
/// <typeparam name="TResult">The type of the result.</typeparam>
public interface IAsyncBoundFunction<TEntity, TArgs, TResult>
    where TEntity : class
{
    /// <summary>
    /// Runs the function.
    /// </summary>
    /// <param name="entity">The entity the function is bound to.</param>
    /// <param name="args">The arguments.</param>
    /// <param name="context">The context of the invocation.</param>
    /// <param name="cancellationToken">Signals cancellation of the invocation.</param>
    /// <returns>The result.</returns>
    ValueTask<TResult> InvokeAsync(TEntity entity, TArgs args, FunctionContext context, CancellationToken cancellationToken);
}

/// <summary>
/// A function bound to an entity set, synchronous.
/// </summary>
/// <typeparam name="TEntity">The entity type of the set.</typeparam>
/// <typeparam name="TArgs">The type of the arguments.</typeparam>
/// <typeparam name="TResult">The type of the result.</typeparam>
public interface ICollectionFunction<TEntity, TArgs, TResult>
    where TEntity : class
{
    /// <summary>
    /// Runs the function.
    /// </summary>
    /// <param name="entities">The entities of the set that the caller may read.</param>
    /// <param name="args">The arguments.</param>
    /// <param name="context">The context of the invocation.</param>
    /// <returns>The result.</returns>
    TResult Invoke(IQueryable<TEntity> entities, TArgs args, FunctionContext context);
}

/// <summary>
/// A function bound to an entity set, asynchronous.
/// </summary>
/// <typeparam name="TEntity">The entity type of the set.</typeparam>
/// <typeparam name="TArgs">The type of the arguments.</typeparam>
/// <typeparam name="TResult">The type of the result.</typeparam>
public interface IAsyncCollectionFunction<TEntity, TArgs, TResult>
    where TEntity : class
{
    /// <summary>
    /// Runs the function.
    /// </summary>
    /// <param name="entities">The entities of the set that the caller may read.</param>
    /// <param name="args">The arguments.</param>
    /// <param name="context">The context of the invocation.</param>
    /// <param name="cancellationToken">Signals cancellation of the invocation.</param>
    /// <returns>The result.</returns>
    ValueTask<TResult> InvokeAsync(IQueryable<TEntity> entities, TArgs args, FunctionContext context, CancellationToken cancellationToken);
}
