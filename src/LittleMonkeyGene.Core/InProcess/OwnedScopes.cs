using System.Security.Claims;
using Microsoft.Extensions.DependencyInjection;

namespace LittleMonkeyGene;

/// <summary>
/// A scope source that creates a scope for each operation and disposes it when the operation ends.
/// </summary>
internal sealed class OwnedScopes : ScopeSource
{
    private readonly IServiceScopeFactory _scopes;

    /// <summary>
    /// Initializes a new instance of the <see cref="OwnedScopes"/> class.
    /// </summary>
    /// <param name="scopes">Creates the scope of each operation; from the root provider, so no scoped service is inherited.</param>
    internal OwnedScopes(IServiceScopeFactory scopes)
    {
        _scopes = scopes;
    }

    /// <inheritdoc/>
    internal override IServiceScopeFactory ScopeFactory => _scopes;

    /// <inheritdoc/>
    internal override async Task<TResult> RunAsync<TResult>(
        object runner,
        ClaimsPrincipal user,
        IReadOnlyList<(Type Type, object Value)> values,
        Func<IServiceProvider, Task<TResult>> run)
    {
        var scope = _scopes.CreateAsyncScope();
        await using (scope.ConfigureAwait(false))
        {
            return await run(scope.ServiceProvider).ConfigureAwait(false);
        }
    }

    /// <inheritdoc/>
    /// <exception cref="InvalidOperationException">Always: only a runner of a request scope can enter it.</exception>
    internal override IServiceProvider Enter(
        object runner,
        ClaimsPrincipal user,
        IReadOnlyList<(Type Type, object Value)> values)
        => throw new InvalidOperationException("Only a runner of a request scope can enter it.");
}
