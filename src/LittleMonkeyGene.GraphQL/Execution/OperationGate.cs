using HotChocolate;
using HotChocolate.Resolvers;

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

    /// <summary>
    /// Runs an operation of a field through the request's operation lock, as <see cref="RunAsync{TResult}"/> does,
    /// waiting for the lock until the request is aborted, and gives its value; a problem that stopped it is the
    /// field's error, as <see cref="Refused"/> gives it.
    /// </summary>
    /// <typeparam name="T">The type of the operation's value.</typeparam>
    /// <param name="context">The field's resolver context.</param>
    /// <param name="state">The request's state.</param>
    /// <param name="operation">Starts the operation.</param>
    /// <returns>The operation's value.</returns>
    /// <exception cref="GraphQLException">The operation was stopped by a problem.</exception>
    internal static async Task<T> RequireAsync<T>(
        IResolverContext context,
        GraphQLRequestState state,
        Func<Task<ApiResult<T>>> operation)
    {
        var result = await RunAsync(state, operation, context.RequestAborted).ConfigureAwait(false);
        return result.IsSuccess
            ? result.Value
            : throw Refused(result.Problem!, state, context);
    }

    /// <summary>
    /// Runs an operation of a field that has no value, such as a delete, as <see cref="RequireAsync{T}"/> does.
    /// </summary>
    /// <param name="context">The field's resolver context.</param>
    /// <param name="state">The request's state.</param>
    /// <param name="operation">Starts the operation.</param>
    /// <returns>A task that completes when the operation has succeeded.</returns>
    /// <exception cref="GraphQLException">The operation was stopped by a problem.</exception>
    internal static async Task RequireAsync(
        IResolverContext context,
        GraphQLRequestState state,
        Func<Task<ApiResult>> operation)
    {
        var result = await RunAsync(state, operation, context.RequestAborted).ConfigureAwait(false);
        if (!result.IsSuccess)
        {
            throw Refused(result.Problem!, state, context);
        }
    }

    /// <summary>
    /// Gives the error of a field whose operation was stopped by a problem, through <see cref="ProblemErrors.ToError"/>,
    /// on the field's path.
    /// </summary>
    /// <param name="problem">Why the operation was stopped.</param>
    /// <param name="state">The request's state, whose user tells a denial of an anonymous caller apart.</param>
    /// <param name="context">The field's resolver context.</param>
    /// <returns>The exception to throw.</returns>
    internal static GraphQLException Refused(Problem problem, GraphQLRequestState state, IResolverContext context)
        => new(ProblemErrors.ToError(problem, state.User, context.Path));
}
