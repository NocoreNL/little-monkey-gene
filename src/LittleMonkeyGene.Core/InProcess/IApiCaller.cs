namespace LittleMonkeyGene;

/// <summary>
/// What a query description needs from the caller it was started from: a way to run one operation on the caller's
/// behalf, without knowing the type of the database context.
/// </summary>
internal interface IApiCaller
{
    /// <summary>
    /// Gets the hook table, so that a query description can check its navigations when it is written.
    /// </summary>
    ApiModel Model { get; }

    /// <summary>
    /// Runs one operation in a new scope, as described on <see cref="OperationRunner{TContext}"/>.
    /// </summary>
    /// <typeparam name="TResult">The type of the operation's value.</typeparam>
    /// <param name="analyse">
    /// Touches the operation's root and adds every lambda to the session; runs before any hook. Returns a problem,
    /// such as a missing entity set, that ends the operation.
    /// </param>
    /// <param name="execute">Builds and runs the query once the session is prepared; never called after a denial.</param>
    /// <param name="cancellationToken">Signals cancellation of the operation.</param>
    /// <returns>The value, or the problem that stopped the operation.</returns>
    Task<ApiResult<TResult>> RunAsync<TResult>(
        Func<ApiModel, GuardSession, Problem?> analyse,
        Func<ApiModel, OperationScope, GuardSession, CancellationToken, Task<TResult>> execute,
        CancellationToken cancellationToken);
}
