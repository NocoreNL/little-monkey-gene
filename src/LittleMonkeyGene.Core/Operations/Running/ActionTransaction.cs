using System.Diagnostics.CodeAnalysis;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace LittleMonkeyGene;

/// <summary>
/// Runs an action as one unit of work: each attempt locates what the action is bound to, runs the body on a context of
/// its own and authorizes what the body read; the result type's read is authorized before the commit, and the bound
/// entity's token is read in the transaction. After the commit, and after the after-commit hooks of the action's
/// writes, the body's own callbacks run; their failures are logged and change nothing.
/// </summary>
internal sealed class ActionTransaction : UnitTransaction<ActionTransaction.Body>
{
    private readonly ApiModel _model;
    private readonly OperationScope _scope;
    private readonly OperationScope _resultScope;
    private readonly OperationCall _call;
    private readonly EntityBinding? _bound;
    private readonly ILogger? _logger;

    /// <summary>
    /// Initializes a new instance of the <see cref="ActionTransaction"/> class.
    /// </summary>
    /// <param name="model">The hook table.</param>
    /// <param name="scope">The invocation's scope, with the unit.</param>
    /// <param name="resultScope">The scope the result's read is authorized on, without the invocation or the unit.</param>
    /// <param name="call">The call.</param>
    /// <param name="bound">The binding of the bound entity type, or <see langword="null"/>.</param>
    /// <param name="logger">Where a refused save and failures after the commit are logged, if anywhere.</param>
    internal ActionTransaction(
        ApiModel model,
        OperationScope scope,
        OperationScope resultScope,
        OperationCall call,
        EntityBinding? bound,
        ILogger? logger)
        : base(scope.DbContext, scope.Unit!, logger)
    {
        _model = model;
        _scope = scope;
        _resultScope = resultScope;
        _call = call;
        _bound = bound;
        _logger = logger;
    }

    /// <inheritdoc/>
    protected override string DirectChanges => $"the direct changes of action {_call.Operation.Name}";

    /// <inheritdoc/>
    /// <remarks>
    /// Locates what the action is bound to, runs the body on a context of its own, closes the context, and authorizes
    /// the read of every entity type <see cref="FunctionContext.Query"/> handed out.
    /// </remarks>
    protected override async Task<(Problem? Problem, Body? Result)> AttemptAsync(CancellationToken attemptToken)
    {
        var state = new OperationState(_scope.User, _scope.Invocation!) { Unit = _scope.Unit, Db = _scope.DbContext };
        var callbacks = new List<Func<CancellationToken, ValueTask>>();
        state.AfterCommit = callbacks.Add;
        var (api, query) = OperationSteps.Open(_model, _scope, state);

        var (missing, target) = await OperationSteps.FindTargetAsync(_bound, _call, _model, _scope, api, OperationMode.Action, attemptToken).ConfigureAwait(false);
        if (missing is not null)
        {
            return (missing, null);
        }

        ActionOutcome outcome;
        try
        {
            outcome = (ActionOutcome)(await _call.Operation.InvokeAsync(_scope.Services, target, _call.Args, new ActionContext(state), attemptToken)
                .ConfigureAwait(false))!;
        }
        finally
        {
            state.Return();
        }

        if (outcome.Problem is { } failed)
        {
            return (failed, null);
        }

        var located = _call.Operation.Binding == BindingKind.Entity ? target : null;
        return await OperationSteps.AuthorizeTouchedAsync(query, _scope, attemptToken).ConfigureAwait(false) is { } denied
            ? (denied, null)
            : (null, new Body(outcome.Value, located, null, callbacks));
    }

    /// <inheritdoc/>
    /// <remarks>The read of the result type, on the outer scope, without the invocation and outside the unit.</remarks>
    protected override ValueTask<Problem?> AuthorizeResultAsync(CancellationToken attemptToken)
        => new(OperationSteps.AuthorizeResultAsync(_model, _resultScope, _call.Operation, attemptToken));

    /// <inheritdoc/>
    /// <remarks>
    /// The bound entity's token as committed, read in the transaction before any after-commit work could change the
    /// entity.
    /// </remarks>
    protected override async Task<Body> CompleteAsync(Body result, CancellationToken attemptToken)
        => result.Target is { } target
            ? result with { Token = await _bound!.Accept(new CommittedToken(_scope.DbContext, target, attemptToken)).ConfigureAwait(false) }
            : result;

    /// <inheritdoc/>
    /// <remarks>The body's callbacks, in the order it registered them; a failing one is logged and changes nothing.</remarks>
    protected override async Task CommittedAsync(Body result, CancellationToken cancellationToken)
    {
        foreach (var callback in result.Callbacks)
        {
            try
            {
                await callback(cancellationToken).ConfigureAwait(false);
            }
#pragma warning disable CA1031 // The action has committed; a failing side effect must not change the response.
            catch (Exception exception)
#pragma warning restore CA1031
            {
                if (_logger is not null)
                {
                    Log.AfterCommitCallbackFailed(_logger, exception, _call.Operation.Name);
                }
            }
        }
    }

    /// <summary>
    /// What one run of the body gave, and once committed, the bound entity's token.
    /// </summary>
    /// <param name="Value">What the body returned.</param>
    /// <param name="Target">The entity the action is bound to, located in this attempt; <see langword="null"/> otherwise.</param>
    /// <param name="Token">The bound entity's concurrency token as committed, when its type has one.</param>
    /// <param name="Callbacks">The callbacks the body registered with <see cref="ActionContext.AfterCommit"/>.</param>
    internal sealed record Body(object? Value, object? Target, ConcurrencyToken? Token, IReadOnlyList<Func<CancellationToken, ValueTask>> Callbacks);

    /// <summary>
    /// Reads the concurrency token of the bound entity in the unit's transaction, with its entity type closed.
    /// </summary>
    /// <param name="db">The action's database context.</param>
    /// <param name="target">The bound entity.</param>
    /// <param name="ct">Signals cancellation.</param>
    private sealed class CommittedToken(DbContext db, object target, CancellationToken ct) : IEntityBindingVisitor<Task<ConcurrencyToken?>>
    {
        /// <inheritdoc/>
        public Task<ConcurrencyToken?> Visit<[DynamicallyAccessedMembers(Trimming.EntityMembers)] T>(EntityBinding<T> binding)
            where T : class
            => WriteRunner.ReadTokenAsync(db, (T)target, ct);
    }
}
