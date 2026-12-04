using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using System.Security.Claims;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace LittleMonkeyGene;

/// <summary>
/// Creates callers for protocol adapters, whose operations run in the service scope of the current request instead
/// of a new scope per operation.
/// </summary>
internal static class RequestCallers
{
    /// <summary>
    /// The caller that ran the first operation in each request scope, kept for as long as the scope lives.
    /// </summary>
    private static readonly ConditionalWeakTable<IServiceProvider, Owner> Owners = new();

    /// <summary>
    /// Checks that an operation in a request scope runs for the caller that ran the scope's first operation: the same
    /// runner, the same user and the same values. Caller context classes set scoped state, and an optional class that
    /// a later caller does not apply would leave what the earlier caller's class set (a tenant) in place.
    /// </summary>
    /// <param name="requestServices">The request's service provider.</param>
    /// <param name="runner">The runner of the operation.</param>
    /// <param name="user">The caller.</param>
    /// <param name="values">The values passed with <c>With</c>.</param>
    /// <exception cref="InvalidOperationException">An earlier operation in the scope ran for a different caller.</exception>
    internal static void Enter(
        IServiceProvider requestServices,
        object runner,
        ClaimsPrincipal user,
        IReadOnlyList<(Type Type, object Value)> values)
    {
        var owner = Owners.GetValue(requestServices, _ => new Owner(runner, user, [.. values]));
        if (!ReferenceEquals(owner.Runner, runner) || !ReferenceEquals(owner.User, user) || !owner.Values.SequenceEqual(values))
        {
            throw new InvalidOperationException(
                "A request scope serves one caller: its operations must run for one user with the same values, so that "
                + "none inherits scoped state that the caller context classes of another set.");
        }
    }

    /// <summary>
    /// Creates a caller whose operations run in <paramref name="requestServices"/>.
    /// </summary>
    /// <typeparam name="TContext">The database context whose entities the API exposes.</typeparam>
    /// <param name="requestServices">The request's service provider; it is not disposed by the operations.</param>
    /// <param name="model">The hook table.</param>
    /// <param name="user">The caller.</param>
    /// <param name="values">The values for the caller context classes, with their static types.</param>
    /// <param name="logger">Receives failures that must not change a result, such as a failing after-commit hook; a logger in the <see cref="Log.Category"/> category. Optional.</param>
    /// <returns>A caller that runs its operations in the request scope.</returns>
    internal static ApiCaller<TContext> Create<[DynamicallyAccessedMembers(Trimming.ContextMembers)] TContext>(
        IServiceProvider requestServices,
        ApiModel model,
        ClaimsPrincipal user,
        IReadOnlyList<(Type Type, object Value)> values,
        ILogger? logger)
        where TContext : DbContext
        => new(new OperationRunner<TContext>(requestServices, model, logger), user, [.. values]);

    private sealed record Owner(object Runner, ClaimsPrincipal User, (Type Type, object Value)[] Values);
}
