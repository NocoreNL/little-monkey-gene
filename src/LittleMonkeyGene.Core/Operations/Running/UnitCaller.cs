using System.Diagnostics.CodeAnalysis;
using Microsoft.Extensions.Logging;

namespace LittleMonkeyGene;

/// <summary>
/// The caller an operation's body reads and writes through: every query started from it runs as a step inside the
/// operation, on the operation's own scope (its services, database context, caller and invocation), with a guard
/// session of its own. It never enters the request's callers or applies caller context classes again; the operation
/// already did. Writes run through the full write pipeline inside the action's unit of work
/// (<see cref="OperationScope.Unit"/>); a function has no unit, and cannot write.
/// </summary>
/// <param name="model">The hook table of the operation.</param>
/// <param name="scope">The scope every step runs on.</param>
/// <param name="state">
/// The state of the operation's context; once the operation has returned, or a save of its unit has failed, every call throws.
/// </param>
internal sealed class UnitCaller(ApiModel model, OperationScope scope, OperationState state) : IApiCaller, IActionApi
{
    /// <inheritdoc/>
    ApiModel IApiCaller.Model => model;

    /// <inheritdoc/>
    /// <remarks>
    /// Always <see langword="null"/>: inside a unit the after-commit hooks are queued, and the unit's owner logs their failures.
    /// </remarks>
    ILogger? IApiCaller.Logger => null;

    /// <summary>
    /// Starts a query at the entity set of <typeparamref name="T"/>, run as a step of the operation.
    /// </summary>
    /// <typeparam name="T">The entity type.</typeparam>
    /// <returns>An empty query description.</returns>
    /// <exception cref="InvalidOperationException">The operation has returned, or its unit is poisoned.</exception>
    public ApiQuery<T> Query<[DynamicallyAccessedMembers(Trimming.EntityMembers)] T>()
        where T : class
    {
        state.ThrowIfUnusable();

        // The operation is the host's own code: it may address a nested-only set at the top level.
        return new(this, new QuerySource<T>.Root(nestedOnlyAllowed: true));
    }

    /// <inheritdoc/>
    /// <exception cref="InvalidOperationException">The operation has returned, or its unit is poisoned.</exception>
    ApiQuery<T> IApiCaller.ReadAgain<[DynamicallyAccessedMembers(Trimming.EntityMembers)] T>()
        => Query<T>();

    /// <summary>
    /// Inserts one item through the insert hooks, inside the action's unit of work.
    /// </summary>
    /// <typeparam name="T">The entity type.</typeparam>
    /// <param name="item">The item to insert.</param>
    /// <param name="cancellationToken">Signals cancellation.</param>
    /// <returns>The inserted item, or the problem that stopped the insert.</returns>
    /// <exception cref="InvalidOperationException">
    /// The operation is a function, it has returned, or its unit is poisoned.
    /// </exception>
    /// <exception cref="ArgumentException">The item's runtime type has an entity registration of its own.</exception>
    public async Task<ApiResult<T>> InsertAsync<T>(T item, CancellationToken cancellationToken = default)
        where T : class
    {
        ArgumentNullException.ThrowIfNull(item);
        model.RequireOwnType(typeof(T), item, "insert");
        return (await WriteAsync<T>(b => b.InsertAsync(item, scope, null, cancellationToken)).ConfigureAwait(false)).ToItem<T>();
    }

    /// <summary>
    /// Updates one entity through the update hooks, inside the action's unit of work.
    /// </summary>
    /// <typeparam name="T">The entity type.</typeparam>
    /// <param name="key">The key value; for a composite key an <see cref="object"/> array in key order.</param>
    /// <param name="changes">Sets the properties to change.</param>
    /// <param name="expected">The concurrency token the entity was read with, or <see langword="null"/>.</param>
    /// <param name="cancellationToken">Signals cancellation.</param>
    /// <returns>The updated entity with its token, or the problem that stopped the update.</returns>
    /// <exception cref="InvalidOperationException">
    /// The operation is a function, it has returned, or its unit is poisoned.
    /// </exception>
    public async Task<ApiResult<Versioned<T>>> UpdateAsync<T>(
        object key,
        Action<Changes<T>> changes,
        ConcurrencyToken? expected = null,
        CancellationToken cancellationToken = default)
        where T : class
    {
        ArgumentNullException.ThrowIfNull(key);
        ArgumentNullException.ThrowIfNull(changes);
        var list = new Changes<T>();
        changes(list);
        return (await WriteAsync<T>(b => b.UpdateAsync(key, list.List, expected, scope, null, cancellationToken)).ConfigureAwait(false))
            .ToVersioned<T>();
    }

    /// <summary>
    /// Replaces one entity through the update hooks, inside the action's unit of work.
    /// </summary>
    /// <typeparam name="T">The entity type.</typeparam>
    /// <param name="item">The item that holds the key and the new values.</param>
    /// <param name="expected">The concurrency token the entity was read with, or <see langword="null"/>.</param>
    /// <param name="cancellationToken">Signals cancellation.</param>
    /// <returns>The replaced entity with its token, or the problem that stopped the replace.</returns>
    /// <exception cref="InvalidOperationException">
    /// The operation is a function, it has returned, or its unit is poisoned.
    /// </exception>
    /// <exception cref="ArgumentException">The item's runtime type has an entity registration of its own.</exception>
    public async Task<ApiResult<Versioned<T>>> ReplaceAsync<T>(
        T item,
        ConcurrencyToken? expected = null,
        CancellationToken cancellationToken = default)
        where T : class
    {
        ArgumentNullException.ThrowIfNull(item);
        model.RequireOwnType(typeof(T), item, "replace");
        return (await WriteAsync<T>(b => b.ReplaceAsync(item, expected, scope, null, cancellationToken)).ConfigureAwait(false))
            .ToVersioned<T>();
    }

    /// <summary>
    /// Deletes one entity through the delete hooks, inside the action's unit of work.
    /// </summary>
    /// <typeparam name="T">The entity type.</typeparam>
    /// <param name="key">The key value; for a composite key an <see cref="object"/> array in key order.</param>
    /// <param name="expected">The concurrency token the entity was read with, or <see langword="null"/>.</param>
    /// <param name="cancellationToken">Signals cancellation.</param>
    /// <returns>A success, or the problem that stopped the delete.</returns>
    /// <exception cref="InvalidOperationException">
    /// The operation is a function, it has returned, or its unit is poisoned.
    /// </exception>
    public async Task<ApiResult> DeleteAsync<T>(
        object key,
        ConcurrencyToken? expected = null,
        CancellationToken cancellationToken = default)
        where T : class
    {
        ArgumentNullException.ThrowIfNull(key);
        return (await WriteAsync<T>(b => b.DeleteAsync(key, expected, scope, null, cancellationToken)).ConfigureAwait(false)).ToDeleted();
    }

    /// <inheritdoc/>
    ConcurrencyToken IApiCaller.ConcurrencyTokenOf<T>(T entity)
        => ConcurrencyTokens.TokenOf(scope.DbContext.Model, entity, scope.DbContext.GetType().Name);

    /// <inheritdoc/>
    Task<ApiResult<OperationOutcome>> IApiCaller.InvokeAsync(OperationCall call, CancellationToken cancellationToken)
        => throw new NotSupportedException("An operation cannot invoke another operation.");

    /// <inheritdoc/>
    ApiQuery<T> IApiCaller.Compose<[DynamicallyAccessedMembers(Trimming.EntityMembers)] T>(OperationCall call)
        => throw new NotSupportedException("An operation cannot invoke another operation.");

    /// <inheritdoc/>
    async Task<ApiResult<TResult>> IApiCaller.RunAsync<TResult>(
        Func<ApiModel, GuardSession, Problem?> analyse,
        Func<ApiModel, OperationScope, GuardSession, CancellationToken, Task<TResult>> execute,
        CancellationToken cancellationToken)
    {
        state.ThrowIfUnusable();
        var session = new GuardSession(model, scope);
        var problem = analyse(model, session) ?? await session.PrepareAsync(cancellationToken).ConfigureAwait(false);
        if (problem is null)
        {
            return ApiResult<TResult>.Success(await execute(model, scope, session, cancellationToken).ConfigureAwait(false));
        }

        // A function returns a value, not a result, so the runner answers with its first failed read; an action
        // returns a result of its own and decides what a failed read means.
        if (scope.Unit is null)
        {
            state.RecordFailedRead(problem);
        }

        return ApiResult<TResult>.Failure(problem);
    }

    // A write as a step of the action: an entity type that is not exposed is not found; otherwise the binding runs the
    // write on the unit's scope, which keeps it in the unit's transaction and queues its after-commit hooks.
    private Task<WriteResult> WriteAsync<T>(Func<EntityBinding, Task<WriteResult>> write)
        where T : class
    {
        state.ThrowIfUnusable();
        if (scope.Unit is null)
        {
            throw new InvalidOperationException("Writes through the API are not available inside this operation.");
        }

        return model.FindEntity(typeof(T)) is { } binding
            ? write(binding)
            : Task.FromResult(new WriteResult(new Problem(ProblemKind.NotFound, $"There is no entity set of {typeof(T).Name}."), null));
    }
}
