using System.Diagnostics.CodeAnalysis;
using System.Runtime.ExceptionServices;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.Extensions.Logging;

namespace LittleMonkeyGene;

/// <summary>
/// Runs an action as one operation of its caller and as one unit of work: its hooked writes (through
/// <see cref="ActionContext.Api"/>, with the full write pipeline) and its direct writes (through
/// <see cref="ActionContext.Db"/>) share one transaction per attempt of the execution strategy, and commit or roll back
/// together. In this order: the operation's authorizers run (<see cref="Operation.Invoke"/>), then the bound type's
/// (<see cref="Operation.Update"/>); a context with pending changes the host staged is refused; then each attempt
/// starts from the change tracker as it was, opens the transaction, locates the bound entity tracked (or builds the
/// bound collection) with <see cref="Operation.Update"/>, both tracked, and runs the body. A failed body, a hooked
/// write that failed after its hooks started, a save the body swallowed, or a result type the caller may not read
/// rolls the attempt back; otherwise the direct changes left are saved and the unit commits. After the commit the after-commit hooks of the unit's writes run in the order of the writes, then the
/// action's own callbacks; their failures are logged and change nothing. An entity result is read again without the
/// invocation. The context cannot be used once the body has returned.
/// </summary>
internal static class ActionRunner
{
    /// <summary>
    /// Runs the action.
    /// </summary>
    /// <param name="outer">The caller the action runs for; it runs the one outer operation.</param>
    /// <param name="call">The action, its arguments and what it is bound to.</param>
    /// <param name="cancellationToken">Signals cancellation.</param>
    /// <returns>
    /// The materialised result with the bound entity's concurrency token as committed, or the problem that stopped
    /// the action: a denial, a missing or hidden target, a stale token, the body's failure, the failure of a hooked
    /// write the body went past, or a save the database refused.
    /// </returns>
    /// <exception cref="ArgumentException">
    /// The operation is not an action, or the call does not address what it is bound to in the way its binding needs.
    /// </exception>
    /// <exception cref="InvalidOperationException">
    /// The context has pending changes the host staged, or a list result holds more entities than
    /// <see cref="OperationCall.ResultCap"/>.
    /// </exception>
    internal static async Task<ApiResult<OperationOutcome>> RunAsync(IOperationCaller outer, OperationCall call, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(outer);
        ArgumentNullException.ThrowIfNull(call);
        if (call.Operation.Kind != OperationKind.Action)
        {
            throw new ArgumentException($"The operation {call.Operation.Name} is not an action.", nameof(call));
        }

        call.Validate();

        var logger = outer.Logger;
        var result = await outer.RunAsync(
            static (_, _) => null,
            (model, scope, _, ct) => ExecuteAsync(model, scope, call, logger, ct),
            cancellationToken).ConfigureAwait(false);
        return result.IsSuccess ? result.Value : ApiResult<OperationOutcome>.Failure(result.Problem!);
    }

    private static async Task<ApiResult<OperationOutcome>> ExecuteAsync(
        ApiModel model,
        OperationScope outerScope,
        OperationCall call,
        ILogger? logger,
        CancellationToken ct)
    {
        var operation = call.Operation;
        var unit = new UnitOfWork(operation.Name);
        var scope = outerScope with { Invocation = new Invocation(operation.OperationType, operation.Name), Unit = unit };
        var (denied, bound) = await FunctionRunner.AuthorizeAsync(model, scope, operation, Operation.Update, ct).ConfigureAwait(false);
        if (denied is not null)
        {
            return ApiResult<OperationOutcome>.Failure(denied);
        }

        // Changes the host staged are not the action's own: its first hooked write would save them without their hooks.
        var db = scope.DbContext;
        if (db.ChangeTracker.HasChanges())
        {
            throw new InvalidOperationException(
                $"The DbContext has pending changes. Save or discard them before invoking the action {operation.Name}.");
        }

        // What the context tracked before the action, all unchanged: every attempt starts from exactly this.
        var tracked = WriteRunner.Snapshot(db);

        // What leaves the action is authorized and read on the outer scope, without the invocation and outside the
        // unit, so a filter that relaxes inside the action relaxes only what the action reads.
        var resultScope = outerScope with { Invocation = null, Unit = null };
        Attempt attempt;
        try
        {
            attempt = await db.Database.CreateExecutionStrategy().ExecuteAsync(
                attemptCt => AttemptAsync(model, scope, resultScope, call, bound, tracked, attemptCt),
                ct).ConfigureAwait(false);
        }
        catch (DbUpdateException e)
        {
            // Only now, once the strategy has given up: a transient fault is retried first. The attempt rolled back
            // and restored the tracker. Without a poisoned write, what failed was the save of the direct changes left.
            return ApiResult<OperationOutcome>.Failure(
                WriteRunner.SaveFailed(e, unit.PoisonedBy ?? $"the direct changes of action {operation.Name}", logger));
        }

        if (attempt.Problem is { } problem)
        {
            return ApiResult<OperationOutcome>.Failure(problem);
        }

        // The hooks first, in the order of the writes, then the action's own callbacks; failures change nothing.
        foreach (var committed in unit.AfterCommit)
        {
            await committed(logger).ConfigureAwait(false);
        }

        foreach (var callback in attempt.Callbacks)
        {
            try
            {
                await callback(ct).ConfigureAwait(false);
            }
#pragma warning disable CA1031 // The action has committed; a failing side effect must not change the response.
            catch (Exception exception)
#pragma warning restore CA1031
            {
                if (logger is not null)
                {
                    Log.AfterCommitCallbackFailed(logger, exception, operation.Name);
                }
            }
        }

        // Only once every after-commit hook and callback has seen the real values do the entities the unit's writes
        // handed back get the defaults of their hidden properties, and leave the context: no later save stores them.
        // The entities are the context's tracked instances: when this action runs from a committed hook of an outer
        // write to the same entity, the outer write's later hooks see the defaults (nothing is stored).
        foreach (var leave in unit.Leaving)
        {
            leave();
        }

        // The result type's read was authorized before the commit; the entities are read again after it.
        var shaped = await FunctionRunner.ShapeAsync(model, resultScope, call, attempt.Value, resultAuthorized: true, ct).ConfigureAwait(false);
        return shaped.IsSuccess
            ? ApiResult<OperationOutcome>.Success(shaped.Value with { Token = attempt.Token })
            : shaped;
    }

    /// <summary>
    /// Runs one attempt of the unit, inside the execution strategy: everything before the commit runs again on a retry.
    /// </summary>
    /// <param name="model">The hook table.</param>
    /// <param name="scope">The invocation's scope, with the unit.</param>
    /// <param name="resultScope">The scope the result's read is authorized on, without the invocation or the unit.</param>
    /// <param name="call">The call.</param>
    /// <param name="bound">The binding of the bound entity type, or <see langword="null"/>.</param>
    /// <param name="tracked">The entries tracked before the action, with their values then.</param>
    /// <param name="ct">Signals cancellation of the attempt.</param>
    /// <returns>What the attempt committed, or the problem it rolled back for.</returns>
    private static async Task<Attempt> AttemptAsync(
        ApiModel model,
        OperationScope scope,
        OperationScope resultScope,
        OperationCall call,
        EntityBinding? bound,
        List<(EntityEntry Entry, PropertyValues Values)> tracked,
        CancellationToken ct)
    {
        var unit = scope.Unit!;
        var db = scope.DbContext;

        // A retry starts from what the host had, never from what a failed attempt left: the tracker restored first,
        // so that the items an earlier attempt inserted are no longer tracked when their generated values are reset.
        WriteRunner.Restore(db, tracked);
        unit.ResetAttempt();

        var transaction = await db.Database.BeginTransactionAsync(ct).ConfigureAwait(false);
        await using (transaction.ConfigureAwait(false))
        {
            try
            {
                var body = await RunBodyAsync(model, scope, call, bound, ct).ConfigureAwait(false);

                // A body that caught the exception of a failed save and returned success must not commit: the exception
                // leaves as if the body had not caught it, so the strategy retries a transient one and the runner maps
                // the rest as a write's failed save.
                if (body.Problem is null && unit.PoisonedWith is { } swallowed)
                {
                    ExceptionDispatchInfo.Throw(swallowed);
                }

                // A hooked write that failed after its hooks started fails the unit whatever the body returned; a body
                // that returned a failure of its own keeps it, one that returned success answers the write's problem.
                // A result the caller may not read is refused before anything is committed.
                var problem = body.Problem
                    ?? unit.FailedProblem
                    ?? await FunctionRunner.AuthorizeResultAsync(model, resultScope, call.Operation, ct).ConfigureAwait(false);
                if (problem is not null)
                {
                    await transaction.RollbackAsync(ct).ConfigureAwait(false);
                    WriteRunner.Restore(db, tracked);
                    return new Attempt(problem, null, null, []);
                }

                if (db.ChangeTracker.HasChanges())
                {
                    await db.SaveChangesAsync(ct).ConfigureAwait(false);
                }

                // The token as committed, read in the transaction before any after-commit work could change the entity.
                var token = body.Target is { } target
                    ? await bound!.Accept(new CommittedToken(db, target, ct)).ConfigureAwait(false)
                    : null;
                await transaction.CommitAsync(ct).ConfigureAwait(false);
                return new Attempt(null, body.Value, token, body.Callbacks);
            }
            catch
            {
                WriteRunner.Restore(db, tracked);
                throw;
            }
        }
    }

    /// <summary>
    /// Locates what the action is bound to, runs the body on a context of its own, closes the context, and authorizes
    /// the read of every entity type <see cref="FunctionContext.Query"/> handed out.
    /// </summary>
    /// <param name="model">The hook table.</param>
    /// <param name="scope">The invocation's scope, with the unit.</param>
    /// <param name="call">The call.</param>
    /// <param name="bound">The binding of the bound entity type, or <see langword="null"/>.</param>
    /// <param name="ct">Signals cancellation of the attempt.</param>
    /// <returns>The problem that stopped the body, or what it returned, its located entity and its callbacks.</returns>
    private static async Task<Body> RunBodyAsync(
        ApiModel model,
        OperationScope scope,
        OperationCall call,
        EntityBinding? bound,
        CancellationToken ct)
    {
        var state = new OperationState(scope.User, scope.Invocation!) { Unit = scope.Unit, Db = scope.DbContext };
        var callbacks = new List<Func<CancellationToken, ValueTask>>();
        state.AfterCommit = callbacks.Add;
        var (api, query) = FunctionRunner.Open(model, scope, state);

        var (missing, target) = await FunctionRunner.FindTargetAsync(bound, call, model, scope, api, ct).ConfigureAwait(false);
        if (missing is not null)
        {
            return new Body(missing, null, null, callbacks);
        }

        ActionOutcome outcome;
        try
        {
            outcome = (ActionOutcome)(await call.Operation.InvokeAsync(scope.Services, target, call.Args, new ActionContext(state), ct)
                .ConfigureAwait(false))!;
        }
        finally
        {
            state.Return();
        }

        if (outcome.Problem is { } failed)
        {
            return new Body(failed, null, null, callbacks);
        }

        var located = call.Operation.Binding == BindingKind.Entity ? target : null;
        return await FunctionRunner.AuthorizeTouchedAsync(query, scope, ct).ConfigureAwait(false) is { } denied
            ? new Body(denied, null, null, callbacks)
            : new Body(null, outcome.Value, located, callbacks);
    }

    /// <summary>
    /// What one run of the body gave.
    /// </summary>
    /// <param name="Problem">The problem that stopped the body, or <see langword="null"/>.</param>
    /// <param name="Value">What the body returned.</param>
    /// <param name="Target">The entity the action is bound to, located in this attempt; <see langword="null"/> otherwise.</param>
    /// <param name="Callbacks">The callbacks the body registered with <see cref="ActionContext.AfterCommit"/>.</param>
    private sealed record Body(Problem? Problem, object? Value, object? Target, IReadOnlyList<Func<CancellationToken, ValueTask>> Callbacks);

    /// <summary>
    /// What the committed attempt gave, or the problem it rolled back for.
    /// </summary>
    /// <param name="Problem">The problem, or <see langword="null"/> when the attempt committed.</param>
    /// <param name="Value">What the body returned.</param>
    /// <param name="Token">The bound entity's concurrency token as committed, when its type has one.</param>
    /// <param name="Callbacks">The callbacks to run after the commit.</param>
    private sealed record Attempt(Problem? Problem, object? Value, ConcurrencyToken? Token, IReadOnlyList<Func<CancellationToken, ValueTask>> Callbacks);

    /// <summary>
    /// Reads the concurrency token of the bound entity in the unit's transaction, with its entity type closed.
    /// </summary>
    /// <param name="db">The action's database context.</param>
    /// <param name="target">The bound entity.</param>
    /// <param name="ct">Signals cancellation.</param>
    private sealed class CommittedToken(DbContext db, object target, CancellationToken ct) : IEntityBindingVisitor<Task<ConcurrencyToken?>>
    {
        public Task<ConcurrencyToken?> Visit<[DynamicallyAccessedMembers(Trimming.EntityMembers)] T>(EntityBinding<T> binding)
            where T : class
            => WriteRunner.ReadTokenAsync(db, (T)target, ct);
    }
}
