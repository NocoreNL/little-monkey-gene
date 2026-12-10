using System.Diagnostics.CodeAnalysis;
using System.Security.Claims;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace LittleMonkeyGene;

/// <summary>
/// Runs one terminal call of the in-process API as one operation, in this order: a new scope; the caller context
/// classes and the check of the required ones; the database context, so that a context which reads scoped state
/// when it is created sees what the caller passed; once per model, the check of the members the configuration
/// hides; the analysis of every lambda; the guard session's authorization
/// and filter collection; and only then, when nothing was denied, the query. Caller context classes are not hooks,
/// so a lambda the guard refuses still throws before any hook runs.
/// </summary>
/// <typeparam name="TContext">The database context whose entities the API exposes.</typeparam>
/// <remarks>
/// A runner built with a request's service provider instead runs every operation in that scope, which it does not
/// dispose, so that caller context classes fill the state the rest of the request sees.
/// </remarks>
internal sealed class OperationRunner<[DynamicallyAccessedMembers(Trimming.ContextMembers)] TContext>
    where TContext : DbContext
{
    private readonly IServiceScopeFactory? _scopes;
    private readonly IServiceProvider? _requestServices;
    private readonly ApiModel _model;
    private readonly ILogger? _logger;

    /// <summary>
    /// Initializes a new instance of the <see cref="OperationRunner{TContext}"/> class that creates a new scope for each operation.
    /// </summary>
    /// <param name="scopes">Creates the scope of each operation; from the root provider, so no scoped service is inherited.</param>
    /// <param name="model">The hook table.</param>
    /// <param name="logger">Receives failures that must not change a result, such as a failing after-commit hook. Optional.</param>
    internal OperationRunner(IServiceScopeFactory scopes, ApiModel model, ILogger? logger)
    {
        _scopes = scopes;
        _model = model;
        _logger = logger;
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="OperationRunner{TContext}"/> class that runs every operation in the current request's scope.
    /// </summary>
    /// <param name="requestServices">The request's service provider; the runner never disposes its scope.</param>
    /// <param name="model">The hook table.</param>
    /// <param name="logger">Receives failures that must not change a result, such as a failing after-commit hook. Optional.</param>
    internal OperationRunner(IServiceProvider requestServices, ApiModel model, ILogger? logger)
    {
        _requestServices = requestServices;
        _model = model;
        _logger = logger;
    }

    /// <summary>
    /// Gets the hook table.
    /// </summary>
    internal ApiModel Model => _model;

    /// <summary>
    /// Gets the logger that receives failures which must not change a result, or <see langword="null"/>.
    /// </summary>
    internal ILogger? Logger => _logger;

    /// <summary>
    /// Gets the Entity Framework Core model of <typeparamref name="TContext"/>, for what needs the model outside an
    /// operation, such as the concurrency tokens of an entity. Read once per application and kept on the
    /// <see cref="ApiModel"/>, which every runner of the context shares: the first read creates a database context in
    /// a new scope of its own and disposes it at once. No caller context class is applied to that scope, so the
    /// context must not need the caller's state to be created. A request's own context is never created this way.
    /// </summary>
    internal IModel EntityModel => _model.EntityModel ??= ReadEntityModel();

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
    /// A value has no caller context class, a required caller context class was not applied, or the configuration
    /// hides a member it cannot hide, such as a key, a foreign key or a concurrency token.
    /// </exception>
    internal async Task<ApiResult<TResult>> RunAsync<TResult>(
        ClaimsPrincipal user,
        IReadOnlyList<(Type Type, object Value)> values,
        Func<ApiModel, GuardSession, Problem?> analyse,
        Func<ApiModel, OperationScope, GuardSession, CancellationToken, Task<TResult>> execute,
        CancellationToken cancellationToken)
    {
        if (_requestServices is not null)
        {
            RequestCallers.Enter(_requestServices, this, user, values);
            return await RunInScopeAsync(_requestServices, user, values, analyse, execute, cancellationToken).ConfigureAwait(false);
        }

        var scope = _scopes!.CreateAsyncScope();
        await using (scope.ConfigureAwait(false))
        {
            return await RunInScopeAsync(scope.ServiceProvider, user, values, analyse, execute, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Enters the request scope for a caller without running an operation: records the caller as the scope's caller,
    /// as the scope's first operation would, and applies the caller context classes to the scope, so that code which
    /// runs in the request without an operation (a protocol adapter's host fields) sees the caller's scoped state.
    /// Operations still apply the classes again, which must therefore be idempotent.
    /// </summary>
    /// <param name="user">The caller.</param>
    /// <param name="values">The values passed with <c>With</c>, with their static types, in chain order.</param>
    /// <param name="cancellationToken">Signals cancellation.</param>
    /// <returns>A task that completes when the classes are applied.</returns>
    /// <exception cref="InvalidOperationException">
    /// The runner creates a scope per operation; an earlier operation in the scope ran for a different caller; a
    /// value has no caller context class; or a required caller context class was not applied.
    /// </exception>
    internal async Task EnterAsync(
        ClaimsPrincipal user,
        IReadOnlyList<(Type Type, object Value)> values,
        CancellationToken cancellationToken)
    {
        if (_requestServices is null)
        {
            throw new InvalidOperationException("Only a runner of a request scope can enter it.");
        }

        RequestCallers.Enter(_requestServices, this, user, values);
        await ApplyCallerContextsAsync(_requestServices, user, values, cancellationToken).ConfigureAwait(false);
    }

    private IModel ReadEntityModel()
    {
        var scopes = _scopes ?? _requestServices!.GetRequiredService<IServiceScopeFactory>();
        using var scope = scopes.CreateScope();
        var factory = scope.ServiceProvider.GetService<IDbContextFactory<TContext>>();
        if (factory is null)
        {
            return scope.ServiceProvider.GetRequiredService<TContext>().Model;
        }

        using var db = factory.CreateDbContext();
        return db.Model;
    }

    /// <summary>
    /// Runs one operation in a scope. The caller context classes run first, then the database context is created, and
    /// only then are the members the configuration hides checked against its model (<see cref="ApiModel.ThrowIfHiddenMembersInvalid"/>).
    /// On first use with a faulty configuration, the caller context classes therefore have already run when the
    /// refusal is thrown, but no lambda has been analysed and no hook, query or write has run.
    /// </summary>
    /// <typeparam name="TResult">The type of the operation's value.</typeparam>
    /// <param name="services">The scope's service provider.</param>
    /// <param name="user">The caller.</param>
    /// <param name="values">The values passed with <c>With</c>, with their static types, in chain order.</param>
    /// <param name="analyse">Touches the operation's root and adds every lambda to the session; a problem it returns ends the operation.</param>
    /// <param name="execute">Builds and runs the query once the session is prepared.</param>
    /// <param name="cancellationToken">Signals cancellation of the operation.</param>
    /// <returns>The value, or the problem of a missing entity set or a denial.</returns>
    /// <exception cref="InvalidOperationException">
    /// A value has no caller context class, a required caller context class was not applied, or the configuration
    /// hides a member it cannot hide.
    /// </exception>
    private async Task<ApiResult<TResult>> RunInScopeAsync<TResult>(
        IServiceProvider services,
        ClaimsPrincipal user,
        IReadOnlyList<(Type Type, object Value)> values,
        Func<ApiModel, GuardSession, Problem?> analyse,
        Func<ApiModel, OperationScope, GuardSession, CancellationToken, Task<TResult>> execute,
        CancellationToken cancellationToken)
    {
        await ApplyCallerContextsAsync(services, user, values, cancellationToken).ConfigureAwait(false);
        var factory = services.GetService<IDbContextFactory<TContext>>();
        var db = factory is null
            ? services.GetRequiredService<TContext>()
            : await factory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            // The request's context outlives one operation, and may carry the host's own unsaved work, so the tracker
            // is left alone: reads do not track, and an insert refuses a context with pending changes and on failure
            // undoes only what it did.
            // Needs the context's model, so it follows the caller context classes; it precedes every hook and write.
            _model.ThrowIfHiddenMembersInvalid(db.Model);
            var operation = new OperationScope(services, db, user) { Logger = _logger };
            var session = new GuardSession(_model, operation);
            if (analyse(_model, session) is { } missing)
            {
                return ApiResult<TResult>.Failure(missing);
            }

            var denied = await session.PrepareAsync(cancellationToken).ConfigureAwait(false);
            return denied is not null
                ? ApiResult<TResult>.Failure(denied)
                : ApiResult<TResult>.Success(await execute(_model, operation, session, cancellationToken).ConfigureAwait(false));
        }
        catch (OperationProblemException e)
        {
            // A composable function's body is denied or misses its target while the query is built.
            return ApiResult<TResult>.Failure(e.Problem);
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

    private async Task ApplyCallerContextsAsync(
        IServiceProvider services,
        ClaimsPrincipal user,
        IReadOnlyList<(Type Type, object Value)> values,
        CancellationToken cancellationToken)
    {
        // The classes for the user first, then those for each value in chain order. The whole plan is checked before
        // any class runs, so a caller mistake leaves nothing half applied.
        var plan = _model.FindCallerContexts(typeof(ClaimsPrincipal)).Select(r => (Registration: r, Value: (object)user)).ToList();
        foreach (var (type, value) in values)
        {
            var registrations = _model.FindCallerContexts(type);
            if (registrations.Count == 0)
            {
                throw new InvalidOperationException(
                    $"No caller context class is registered for {type.FullName}, so the value passed with With would be ignored.");
            }

            plan.AddRange(registrations.Select(r => (r, value)));
        }

        // Required is per class: one application through any of its value types satisfies it.
        var applied = plan.Select(p => p.Registration.ClassType).ToHashSet();
        var missing = _model.CallerContexts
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
