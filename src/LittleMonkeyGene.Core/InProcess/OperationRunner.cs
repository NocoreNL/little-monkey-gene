using System.Diagnostics.CodeAnalysis;
using System.Security.Claims;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace LittleMonkeyGene;

/// <summary>
/// Runs one terminal call of the in-process API as one operation, in this order: a new scope; the caller context
/// classes and the check of the required ones; the database context, so that a context which reads scoped state
/// when it is created sees what the caller passed; the analysis of every lambda; the guard session's authorization
/// and filter collection; and only then, when nothing was denied, the query. Caller context classes are not hooks,
/// so a lambda the guard refuses still throws before any hook runs.
/// </summary>
/// <typeparam name="TContext">The database context whose entities the API exposes.</typeparam>
/// <param name="scopes">Creates the scope of each operation; from the root provider, so no scoped service is inherited.</param>
/// <param name="model">The hook table.</param>
internal sealed class OperationRunner<[DynamicallyAccessedMembers(Trimming.ContextMembers)] TContext>(IServiceScopeFactory scopes, ApiModel model)
    where TContext : DbContext
{
    /// <summary>
    /// Gets the hook table.
    /// </summary>
    internal ApiModel Model => model;

    /// <summary>
    /// Runs one operation.
    /// </summary>
    /// <typeparam name="TResult">The type of the operation's value.</typeparam>
    /// <param name="user">The caller.</param>
    /// <param name="values">The values passed with <c>With</c>, with their static types, in chain order.</param>
    /// <param name="analyse">Touches the operation's root and adds every lambda to the session; a problem it returns ends the operation.</param>
    /// <param name="execute">Builds and runs the query once the session is prepared.</param>
    /// <param name="cancellationToken">Signals cancellation of the operation.</param>
    /// <returns>The value, or the problem of a missing entity set or a denial.</returns>
    /// <exception cref="NotSupportedException">A lambda contains an expression the guard does not accept.</exception>
    /// <exception cref="InvalidOperationException">
    /// A value has no caller context class, or a required caller context class was not applied.
    /// </exception>
    internal async Task<ApiResult<TResult>> RunAsync<TResult>(
        ClaimsPrincipal user,
        IReadOnlyList<(Type Type, object Value)> values,
        Func<ApiModel, GuardSession, Problem?> analyse,
        Func<ApiModel, OperationScope, GuardSession, CancellationToken, Task<TResult>> execute,
        CancellationToken cancellationToken)
    {
        var scope = scopes.CreateAsyncScope();
        await using (scope.ConfigureAwait(false))
        {
            var services = scope.ServiceProvider;
            await ApplyCallerContextsAsync(services, user, values, cancellationToken).ConfigureAwait(false);
            var factory = services.GetService<IDbContextFactory<TContext>>();
            var db = factory is null
                ? services.GetRequiredService<TContext>()
                : await factory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                var operation = new OperationScope(services, db, user);
                var session = new GuardSession(model, operation);
                if (analyse(model, session) is { } missing)
                {
                    return ApiResult<TResult>.Failure(missing);
                }

                var denied = await session.PrepareAsync(cancellationToken).ConfigureAwait(false);
                return denied is not null
                    ? ApiResult<TResult>.Failure(denied)
                    : ApiResult<TResult>.Success(await execute(model, operation, session, cancellationToken).ConfigureAwait(false));
            }
            finally
            {
                // A context from the factory belongs to the operation; one from the scope is disposed with it.
                if (factory is not null)
                {
                    await db.DisposeAsync().ConfigureAwait(false);
                }
            }
        }
    }

    private async Task ApplyCallerContextsAsync(
        IServiceProvider services,
        ClaimsPrincipal user,
        IReadOnlyList<(Type Type, object Value)> values,
        CancellationToken cancellationToken)
    {
        // The classes for the user first, then those for each value in chain order. The whole plan is checked before
        // any class runs, so a caller mistake leaves nothing half applied.
        var plan = model.FindCallerContexts(typeof(ClaimsPrincipal)).Select(r => (Registration: r, Value: (object)user)).ToList();
        foreach (var (type, value) in values)
        {
            var registrations = model.FindCallerContexts(type);
            if (registrations.Count == 0)
            {
                throw new InvalidOperationException(
                    $"No caller context class is registered for {type.FullName}, so the value passed with With would be ignored.");
            }

            plan.AddRange(registrations.Select(r => (r, value)));
        }

        // Required is per class: one application through any of its value types satisfies it.
        var applied = plan.Select(p => p.Registration.ClassType).ToHashSet();
        var missing = model.CallerContexts
            .Where(r => !r.Optional && !applied.Contains(r.ClassType))
            .GroupBy(r => r.ClassType)
            .Select(g => $"{g.Key.FullName} (pass {string.Join(" or ", g.Select(r => r.ValueType.Name))})")
            .ToList();
        if (missing.Count > 0)
        {
            throw new InvalidOperationException(
                $"Required caller context classes were not applied: {string.Join("; ", missing)}.");
        }

        foreach (var (registration, value) in plan)
        {
            await registration.Apply(services, value, cancellationToken).ConfigureAwait(false);
        }
    }
}
