using System.Security.Claims;
using Microsoft.Extensions.DependencyInjection;

namespace LittleMonkeyGene;

/// <summary>
/// Where an <see cref="OperationRunner{TContext}"/> gets the scope of its operations: a new one for each operation,
/// or the current request's.
/// </summary>
internal abstract class ScopeSource
{
    /// <summary>
    /// Gets the factory that creates scopes, for what needs a scope outside an operation, such as reading the model.
    /// </summary>
    internal abstract IServiceScopeFactory ScopeFactory { get; }

    /// <summary>
    /// Runs one operation in a scope of this source.
    /// </summary>
    /// <typeparam name="TResult">The type of the operation's result.</typeparam>
    /// <param name="runner">The runner of the operation.</param>
    /// <param name="user">The caller.</param>
    /// <param name="values">The values passed with <c>With</c>, with their static types, in chain order.</param>
    /// <param name="run">Runs the operation with the scope's service provider.</param>
    /// <returns>The result of <paramref name="run"/>.</returns>
    /// <exception cref="InvalidOperationException">An earlier operation in a request scope ran for a different caller.</exception>
    internal abstract Task<TResult> RunAsync<TResult>(
        object runner,
        ClaimsPrincipal user,
        IReadOnlyList<(Type Type, object Value)> values,
        Func<IServiceProvider, Task<TResult>> run);

    /// <summary>
    /// Enters the scope for a caller without running an operation.
    /// </summary>
    /// <param name="runner">The runner of the operation.</param>
    /// <param name="user">The caller.</param>
    /// <param name="values">The values passed with <c>With</c>, with their static types, in chain order.</param>
    /// <returns>The scope's service provider.</returns>
    /// <exception cref="InvalidOperationException">This source creates a scope per operation, or an earlier operation in the scope ran for a different caller.</exception>
    internal abstract IServiceProvider Enter(
        object runner,
        ClaimsPrincipal user,
        IReadOnlyList<(Type Type, object Value)> values);
}
