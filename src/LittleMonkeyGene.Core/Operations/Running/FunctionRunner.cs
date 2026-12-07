using System.Collections;
using System.Diagnostics.CodeAnalysis;

namespace LittleMonkeyGene;

/// <summary>
/// Runs a function as one read operation of its caller, so that the caller context classes are applied once. Inside
/// it, in this order: the invocation is set on the scope; the operation's authorizers run (<see cref="Operation.Invoke"/>),
/// then the bound type's (<see cref="Operation.Read"/>); the bound entity is located untracked through its filters, or
/// the bound collection is built with them; the body runs, its reads through <see cref="FunctionContext.Api"/> as steps
/// of the operation; the read of every entity type <see cref="FunctionContext.Query"/> handed out is authorized,
/// and a denial discards the value; finally an entity result is read again through the filters without the
/// invocation. The context cannot be used once the body has returned. A composable function is not run here: its body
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
    internal static async Task<ApiResult<OperationOutcome>> RunAsync(IApiCaller outer, OperationCall call, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(outer);
        ArgumentNullException.ThrowIfNull(call);
        var operation = call.Operation;
        if (operation.Kind != OperationKind.Function)
        {
            throw new ArgumentException($"The operation {operation.Name} is not a function.", nameof(call));
        }

        if (operation.Shape == ResultShape.Query)
        {
            throw new ArgumentException($"The function {operation.Name} returns a query; compose it instead.", nameof(call));
        }

        call.Validate();

        var result = await outer.RunAsync(
            static (_, _) => null,
            (model, scope, _, ct) => ExecuteAsync(model, scope, call, ct),
            cancellationToken).ConfigureAwait(false);
        return result.IsSuccess ? result.Value : ApiResult<OperationOutcome>.Failure(result.Problem!);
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
        if (await operation.AuthorizeAsync(scope, ct).ConfigureAwait(false) is { } denied)
        {
            return ApiResult<object?>.Failure(denied);
        }

        var bound = operation.BoundType is { } boundType
            ? model.FindEntity(boundType) ?? throw new InvalidOperationException($"{boundType.Name} is not registered in the API model.")
            : null;
        if (bound is not null && await bound.AuthorizeAsync(Operation.Read, scope, ct).ConfigureAwait(false) is { } boundDenied)
        {
            return ApiResult<object?>.Failure(boundDenied);
        }

        var state = new OperationState(scope.User, invocation);
        var api = new UnitCaller(model, scope, state);
        var query = new ApiQuerySource(model, scope, state);
        state.Api = api;
        state.Query = query;

        object? target = null;
        if (bound is not null)
        {
            var (missing, located) = await bound.Accept(new BoundTarget(call, model, scope, api, ct)).ConfigureAwait(false);
            if (missing is not null)
            {
                return ApiResult<object?>.Failure(missing);
            }

            target = located;
        }

        object? value;
        try
        {
            value = await operation.InvokeAsync(scope.Services, target, call.Args, new FunctionContext(state), ct).ConfigureAwait(false);
        }
        finally
        {
            state.Return();
        }

        // Functions only read, so a value computed from a set the caller may not read is simply discarded.
        foreach (var touched in query.Touched())
        {
            if (await touched.AuthorizeAsync(Operation.Read, scope, ct).ConfigureAwait(false) is { } touchedDenied)
            {
                return ApiResult<object?>.Failure(touchedDenied);
            }
        }

        return ApiResult<object?>.Success(value);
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
        return await ShapeAsync(model, outerScope with { Invocation = null }, call, body.Value, ct).ConfigureAwait(false);
    }

    private static async Task<ApiResult<OperationOutcome>> ShapeAsync(
        ApiModel model,
        OperationScope scope,
        OperationCall call,
        object? value,
        CancellationToken ct)
    {
        var operation = call.Operation;
        if (operation.Shape is not (ResultShape.Entity or ResultShape.EntityList))
        {
            // The model refuses value types that could hold an entity; this catches one that slipped past the declared type.
            return EntityCarriage.Carries(model, value)
                ? throw new InvalidOperationException(EntityCarriage.Message(operation))
                : ApiResult<OperationOutcome>.Success(new OperationOutcome(value));
        }

        var binding = model.FindEntity(operation.ResultEntityType!)
            ?? throw new InvalidOperationException($"{operation.ResultEntityType!.Name} is not registered in the API model.");
        if (await binding.AuthorizeAsync(Operation.Read, scope, ct).ConfigureAwait(false) is { } denied)
        {
            return ApiResult<OperationOutcome>.Failure(denied);
        }

        if (operation.Shape == ResultShape.Entity)
        {
            var read = value is null ? [] : await binding.RereadAsync([value], scope, 1, operation.Name, ct).ConfigureAwait(false);
            return ApiResult<OperationOutcome>.Success(new OperationOutcome(read.Count == 0 ? null : read[0]));
        }

        if (value is null)
        {
            return ApiResult<OperationOutcome>.Success(new OperationOutcome(null));
        }

        // A collection in memory is counted whole, so the message gives its size; a lazy sequence is read no further than
        // one past the cap, so the cap bounds the work, and its count in the message is that bound.
        var sequence = ((IEnumerable)value).Cast<object?>();
        var items = value is ICollection or IReadOnlyCollection<object?>
            ? sequence.ToList()
            : [.. sequence.Take(call.ResultCap < int.MaxValue ? call.ResultCap + 1 : int.MaxValue)];
        return ApiResult<OperationOutcome>.Success(
            new OperationOutcome(await binding.RereadAsync(items, scope, call.ResultCap, operation.Name, ct).ConfigureAwait(false)));
    }

    /// <summary>
    /// Finds what a bound function runs on, with the bound entity type closed: the entity, located untracked through
    /// the root filters with <see cref="Operation.Read"/>; or the collection, from the call's query or the whole set,
    /// filtered on the invocation's scope.
    /// </summary>
    /// <param name="call">The call.</param>
    /// <param name="model">The hook table.</param>
    /// <param name="scope">The invocation's scope.</param>
    /// <param name="api">The caller the operation reads through.</param>
    /// <param name="ct">Signals cancellation.</param>
    private sealed class BoundTarget(OperationCall call, ApiModel model, OperationScope scope, UnitCaller api, CancellationToken ct)
        : IEntityBindingVisitor<Task<(Problem? Problem, object? Target)>>
    {
        public async Task<(Problem? Problem, object? Target)> Visit<[DynamicallyAccessedMembers(Trimming.EntityMembers)] T>(
            EntityBinding<T> binding)
            where T : class
        {
            var name = call.Operation.Name;
            if (call.Operation.Binding == BindingKind.Entity)
            {
                var key = call.Key
                    ?? throw new ArgumentException($"The function {name} is bound to one entity of '{binding.SetName}'; the call needs its key.", nameof(call));
                var (problem, target) = await TargetLocator<T>
                    .LocateAsync(binding, key, call.Expected, call.Path, Operation.Read, scope, model, ct, tracked: false)
                    .ConfigureAwait(false);
                return (problem, target);
            }

            switch (call.Collection)
            {
                case null:
                    var filters = await binding.CollectFiltersAsync([], Operation.Read, scope, ct).ConfigureAwait(false);
                    return (null, binding.ApplyFilters(binding.Query(scope.DbContext), filters));
                case ApiQuery<T> collection:
                    var built = await collection.On(api).BuildQueryAsync(ct).ConfigureAwait(false);
                    return built.IsSuccess ? (null, built.Value) : (built.Problem, null);
                default:
                    throw new ArgumentException(
                        $"The collection of function {name} must be an ApiQuery<{typeof(T).Name}>, not a {call.Collection.GetType().Name}.",
                        nameof(call));
            }
        }
    }
}
