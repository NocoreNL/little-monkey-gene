using System.Security.Claims;
using Microsoft.EntityFrameworkCore;

namespace LittleMonkeyGene;

/// <summary>
/// What a <see cref="FunctionContext"/> or <see cref="ActionContext"/> hands to the operation: the parts the runner
/// wires in for each invocation. A part that is not wired in throws when the operation asks for it, and every part
/// throws once the operation has returned.
/// </summary>
/// <param name="user">The caller.</param>
/// <param name="invocation">The invocation of the operation.</param>
internal sealed class OperationState(ClaimsPrincipal user, Invocation invocation)
{
    private volatile bool _returned;

    /// <summary>
    /// Gets the caller.
    /// </summary>
    internal ClaimsPrincipal User => Require(user, nameof(User));

    /// <summary>
    /// Gets the invocation.
    /// </summary>
    internal Invocation Invocation => Require(invocation, nameof(Invocation));

    /// <summary>
    /// Gets or sets the reads (and, for an action, the writes) of the API. One slot serves both contexts, so that a
    /// <see cref="FunctionContext"/> reference to an action's context hands out the action's own API: for an action it
    /// is an <see cref="IActionApi"/>.
    /// </summary>
    internal IFunctionApi? Api { get; set; }

    /// <summary>
    /// Gets or sets the filtered entity sets.
    /// </summary>
    internal IApiQuery? Query { get; set; }

    /// <summary>
    /// Gets or sets the database context of an action.
    /// </summary>
    internal DbContext? Db { get; set; }

    /// <summary>
    /// Gets or sets what registers an after-commit callback of an action.
    /// </summary>
    internal Action<Func<CancellationToken, ValueTask>>? AfterCommit { get; set; }

    /// <summary>
    /// Marks the operation as returned: from now on every part throws.
    /// </summary>
    internal void Return() => _returned = true;

    /// <summary>
    /// Throws when the operation has returned.
    /// </summary>
    /// <exception cref="InvalidOperationException">The operation has returned.</exception>
    internal void ThrowIfReturned()
    {
        if (_returned)
        {
            throw new InvalidOperationException(
                $"The context of operation {invocation.Name} can no longer be used: the operation has returned.");
        }
    }

    /// <summary>
    /// Gives a part, unless the operation has returned or the part is not wired in.
    /// </summary>
    /// <typeparam name="T">The type of the part.</typeparam>
    /// <param name="part">The part, or <see langword="null"/> when it is not wired in.</param>
    /// <param name="name">The name of the part, for the message.</param>
    /// <returns>The part.</returns>
    /// <exception cref="InvalidOperationException">The operation has returned.</exception>
    /// <exception cref="NotSupportedException">The part is not wired in.</exception>
    internal T Require<T>(T? part, string name)
        where T : class
    {
        ThrowIfReturned();
        return part ?? throw new NotSupportedException($"{name} is not available in this context.");
    }
}
