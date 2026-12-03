namespace LittleMonkeyGene;

/// <summary>
/// What a query description needs from the caller it was started from: a way to run one operation on the caller's
/// behalf, without knowing the type of the database context.
/// </summary>
internal interface IApiCaller
{
    /// <summary>
    /// Runs one operation in a new scope, as described on <see cref="OperationRunner{TContext}"/>.
    /// </summary>
    /// <typeparam name="TResult">The type of the operation's value.</typeparam>
    /// <param name="analyse">Touches the operation's root and adds every lambda to the session; runs before any hook.</param>
    /// <param name="execute">Builds and runs the query once the session is prepared; never called after a denial.</param>
    /// <param name="cancellationToken">Signals cancellation of the operation.</param>
    /// <returns>The value, or the problem that stopped the operation.</returns>
    Task<ApiResult<TResult>> RunAsync<TResult>(
        Action<GuardSession> analyse,
        Func<ApiModel, OperationScope, GuardSession, CancellationToken, Task<TResult>> execute,
        CancellationToken cancellationToken);
}
