namespace LittleMonkeyGene;

/// <summary>
/// Runs a function as one read operation of its caller, so that the caller context classes are applied once. Inside
/// it, in this order: the invocation is set on the scope; the operation's authorizers run (<see cref="Operation.Invoke"/>),
/// then the bound type's (<see cref="Operation.Read"/>); the bound entity is located untracked through its filters, or
/// the bound collection is built with them; the body runs, its reads through <see cref="FunctionContext.Api"/> as steps
/// of the operation, and the first of them that fails fails the function with its problem; the read of every entity
/// type <see cref="FunctionContext.Query"/> handed out is authorized, and a denial discards the value; finally an entity result is read again through the filters without the
/// invocation, projected by the call's <see cref="OperationCall.Selection"/> when it has one. The context cannot be used once the body has returned. A composable function is not run here: its body
/// runs through <see cref="RunBodyAsync"/> inside the read of the query composed on it (<see cref="QuerySource{T}.Invoked"/>).
/// </summary>
internal static class FunctionRunner
{
    /// <summary>
    /// Runs the function.
    /// </summary>
    /// <param name="outer">The caller the function runs for; it runs the one outer operation.</param>
    /// <param name="call">The function, its arguments and what it is bound to.</param>
    /// <param name="cancellationToken">Signals cancellation.</param>
    /// <returns>The materialised result, or the problem that stopped the function.</returns>
    /// <exception cref="ArgumentException">
    /// The operation is not a function, returns a query (which is composed, not invoked), or the call lacks the key of
    /// an entity-bound function, or its collection is not an <see cref="ApiQuery{T}"/> of the bound type.
    /// </exception>
    /// <exception cref="InvalidOperationException">
    /// A list result holds more entities than <see cref="OperationCall.ResultCap"/>, or the context was used after the body returned.
    /// </exception>
    internal static async Task<ApiResult<OperationOutcome>> RunAsync(IOperationCaller outer, OperationCall call, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(outer);
        ArgumentNullException.ThrowIfNull(call);
        var operation = call.Operation;
        if (operation.Kind == OperationKind.Function && operation.Shape == ResultShape.Query)
        {
            throw new ArgumentException($"The function {operation.Name} returns a query; compose it instead.", nameof(call));
        }

        return await OperationSteps.RunAsync(
            outer,
            call,
            OperationMode.Function,
            (model, scope, ct) => ExecuteAsync(model, scope, call, ct),
            cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Runs the function's body inside an operation that is already running, without shaping what it returns: the
    /// invocation is set on the scope, the operation's and the bound type's authorizers run, the bound target is found,
    /// the body runs, the context is closed, and the read of every entity type <see cref="FunctionContext.Query"/>
    /// handed out is authorized. Both a function's own operation and a composed query's read run their body here.
    /// </summary>
    /// <param name="model">The hook table.</param>
    /// <param name="outerScope">The scope of the operation the body runs in, without an invocation.</param>
    /// <param name="call">The function, its arguments and what it is bound to.</param>
    /// <param name="ct">Signals cancellation.</param>
    /// <returns>What the body returned, or the problem that stopped it.</returns>
    /// <exception cref="ArgumentException">
    /// The call lacks the key of an entity-bound function, or its collection is not an <see cref="ApiQuery{T}"/> of the bound type.
    /// </exception>
    internal static async Task<ApiResult<object?>> RunBodyAsync(
        ApiModel model,
        OperationScope outerScope,
        OperationCall call,
        CancellationToken ct)
    {
        var operation = call.Operation;
        var invocation = new Invocation(operation.OperationType, operation.Name);
        var scope = outerScope with { Invocation = invocation };
        var (denied, bound) = await OperationSteps.AuthorizeAsync(model, scope, operation, OperationMode.Function.Place, ct).ConfigureAwait(false);
        if (denied is not null)
        {
            return ApiResult<object?>.Failure(denied);
        }

        var state = new OperationState(scope.User, invocation);
        var (api, query) = OperationSteps.Open(model, scope, state);
        var (missing, target) = await OperationSteps.FindTargetAsync(bound, call, model, scope, api, OperationMode.Function, ct).ConfigureAwait(false);
        if (missing is not null)
        {
            return ApiResult<object?>.Failure(missing);
        }

        object? value;
        try
        {
            value = await operation.InvokeAsync(scope.Services, target, call.Args, new FunctionContext(state), ct).ConfigureAwait(false);
        }
        catch (Exception exception) when (state.FailedRead is not null && exception is not OperationCanceledException)
        {
            // The body read a failed result (its Value throws, say); the failed read is the function's answer.
            if (scope.Logger is { } logger)
            {
                Log.FailedReadReplacedException(logger, exception, operation.Name);
            }

            value = null;
        }
        finally
        {
            state.Return();
        }

        // A function cannot return a problem, so a read through ctx.Api that failed fails the function with that
        // read's problem, whether the body went on or not.
        if (state.FailedRead is { } failedRead)
        {
            return ApiResult<object?>.Failure(failedRead);
        }

        // Functions only read, so a value computed from a set the caller may not read is simply discarded.
        return await OperationSteps.AuthorizeTouchedAsync(query, scope, ct).ConfigureAwait(false) is { } touchedDenied
            ? ApiResult<object?>.Failure(touchedDenied)
            : ApiResult<object?>.Success(value);
    }

    private static async Task<ApiResult<OperationOutcome>> ExecuteAsync(
        ApiModel model,
        OperationScope outerScope,
        OperationCall call,
        CancellationToken ct)
    {
        var body = await RunBodyAsync(model, outerScope, call, ct).ConfigureAwait(false);
        if (!body.IsSuccess)
        {
            return ApiResult<OperationOutcome>.Failure(body.Problem!);
        }

        // What leaves the operation is filtered without the invocation, so a filter that relaxes inside it relaxes
        // only what the function reads.
        return await OperationSteps.ShapeAsync(model, outerScope with { Invocation = null }, call, body.Value, resultAuthorized: false, ct).ConfigureAwait(false);
    }
}
