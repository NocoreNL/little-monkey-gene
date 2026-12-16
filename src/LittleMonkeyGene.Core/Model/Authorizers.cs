namespace LittleMonkeyGene;

/// <summary>
/// The authorizers of one entity type or operation class, in registration order, and the loop that runs them.
/// </summary>
internal sealed class Authorizers
{
    private readonly List<Func<IServiceProvider, AuthorizeHook>> _resolvers = [];

    /// <summary>
    /// Gets the number of registered authorizers.
    /// </summary>
    internal int Count => _resolvers.Count;

    /// <summary>
    /// Registers an authorizer after the ones already registered.
    /// </summary>
    /// <param name="resolve">Resolves the hook class from the request's services and returns its <c>Authorize</c> method.</param>
    internal void Add(Func<IServiceProvider, AuthorizeHook> resolve) => _resolvers.Add(resolve);

    /// <summary>
    /// Runs the authorizers in registration order, resolving one at a time, and stops at the first rejection. Builds
    /// no context when none is registered.
    /// </summary>
    /// <param name="entityType">The entity type, or the operation class, the context names.</param>
    /// <param name="operation">The operation to authorize.</param>
    /// <param name="scope">The services, database context and caller of the operation.</param>
    /// <param name="cancellationToken">Signals cancellation; the authorizers see it on their context.</param>
    /// <returns>The problem of the first rejection, or <see langword="null"/> when none rejects.</returns>
    internal async ValueTask<Problem?> RunAsync(
        Type entityType,
        Operation operation,
        OperationScope scope,
        CancellationToken cancellationToken)
    {
        if (_resolvers.Count == 0)
        {
            return null;
        }

        var context = HookContexts.Authorize(scope, entityType, operation, cancellationToken);
        foreach (var resolve in _resolvers)
        {
            var result = await resolve(scope.Services)(context).ConfigureAwait(false);
            if (result.IsRejected)
            {
                return result.Problem;
            }
        }

        return null;
    }
}
