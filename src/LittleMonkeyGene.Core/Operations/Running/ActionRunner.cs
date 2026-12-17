using Microsoft.Extensions.Logging;

namespace LittleMonkeyGene;

/// <summary>
/// Runs an action as one operation of its caller and as one unit of work: its hooked writes (through
/// <see cref="ActionContext.Api"/>, with the full write pipeline) and its direct writes (through
/// <see cref="ActionContext.Db"/>) share one transaction per attempt of the execution strategy, and commit or roll back
/// together. In this order: the operation's authorizers run (<see cref="Operation.Invoke"/>), then the bound type's
/// (<see cref="Operation.Update"/>); a context with pending changes the host staged is refused; then each retry
/// starts from the change tracker as it was, and each attempt opens the transaction, locates the bound entity tracked (or builds the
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
        var logger = outer.Logger;
        return await OperationSteps.RunAsync(
            outer,
            call,
            OperationMode.Action,
            (model, scope, ct) => ExecuteAsync(model, scope, call, logger, ct),
            cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Runs the action's body in its unit and shapes what leaves it.
    /// </summary>
    /// <param name="model">The hook table.</param>
    /// <param name="outerScope">The operation's scope, outside the action's invocation and unit.</param>
    /// <param name="call">The call of the action.</param>
    /// <param name="logger">Receives failures that must not change the result.</param>
    /// <param name="ct">Signals cancellation.</param>
    /// <returns>The outcome of the action, or its problem.</returns>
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
        var (denied, bound) = await OperationSteps.AuthorizeAsync(model, scope, operation, OperationMode.Action.Place, ct).ConfigureAwait(false);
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

        // What leaves the action is authorized and read on the outer scope, without the invocation and outside the
        // unit, so a filter that relaxes inside the action relaxes only what the action reads.
        var resultScope = outerScope with { Invocation = null, Unit = null };
        var (problem, committed) = await new ActionTransaction(model, scope, resultScope, call, bound, logger)
            .RunAsync(ct).ConfigureAwait(false);
        if (problem is not null)
        {
            return ApiResult<OperationOutcome>.Failure(problem);
        }

        // The result type's read was authorized before the commit; the entities are read again after it.
        var shaped = await OperationSteps.ShapeAsync(model, resultScope, call, committed!.Value, resultAuthorized: true, ct).ConfigureAwait(false);
        return shaped.IsSuccess
            ? ApiResult<OperationOutcome>.Success(shaped.Value with { Token = committed.Token })
            : shaped;
    }
}
