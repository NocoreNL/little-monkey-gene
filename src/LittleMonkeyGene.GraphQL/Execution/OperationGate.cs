namespace LittleMonkeyGene;

/// <summary>
/// Runs every operation the adapter starts in a request through the request's operation lock: one after another when
/// the request's operations share its database context, at most <see cref="GraphQLOptions.MaxConcurrentOperations"/>
/// side by side when a context factory gives each its own. Hot Chocolate runs root fields in parallel, so without this
/// two root fields would use one context at once, and with a factory a request could open as many connections as it
/// has fields.
/// </summary>
internal static class OperationGate
{
    /// <summary>
    /// Runs an operation, holding the request's operation lock while it runs when the request has one.
    /// </summary>
    /// <typeparam name="TResult">The type of the operation's result.</typeparam>
    /// <param name="state">The request's state.</param>
    /// <param name="operation">Starts the operation.</param>
    /// <param name="cancellationToken">Cancels waiting for the lock.</param>
    /// <returns>What the operation returned.</returns>
    internal static async Task<TResult> RunAsync<TResult>(
        GraphQLRequestState state,
        Func<Task<TResult>> operation,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(state);
        ArgumentNullException.ThrowIfNull(operation);
        if (state.OperationLock is not { } gate)
        {
            return await operation().ConfigureAwait(false);
        }

        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return await operation().ConfigureAwait(false);
        }
        finally
        {
            gate.Release();
        }
    }
}
