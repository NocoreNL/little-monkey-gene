using System.Collections;
using System.Diagnostics.CodeAnalysis;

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
        var (denied, bound) = await AuthorizeAsync(model, scope, operation, Operation.Read, ct).ConfigureAwait(false);
        if (denied is not null)
        {
            return ApiResult<object?>.Failure(denied);
        }

        var state = new OperationState(scope.User, invocation);
        var (api, query) = Open(model, scope, state);
        var (missing, target) = await FindTargetAsync(bound, call, model, scope, api, ct).ConfigureAwait(false);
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
        return await AuthorizeTouchedAsync(query, scope, ct).ConfigureAwait(false) is { } touchedDenied
            ? ApiResult<object?>.Failure(touchedDenied)
            : ApiResult<object?>.Success(value);
    }

    /// <summary>
    /// Runs the authorizers an operation passes before its body: the operation's own (<see cref="Operation.Invoke"/>),
    /// then the bound entity type's, for the operation the body performs on it.
    /// </summary>
    /// <param name="model">The hook table.</param>
    /// <param name="scope">The invocation's scope.</param>
    /// <param name="operation">The operation.</param>
    /// <param name="boundOperation"><see cref="Operation.Read"/> for a function, <see cref="Operation.Update"/> for an action.</param>
    /// <param name="ct">Signals cancellation.</param>
    /// <returns>The denial, if any; and the binding of the bound entity type, if the operation is bound.</returns>
    /// <exception cref="InvalidOperationException">The bound type is not registered in the API model.</exception>
    internal static async Task<(Problem? Denied, EntityBinding? Bound)> AuthorizeAsync(
        ApiModel model,
        OperationScope scope,
        OperationBinding operation,
        Operation boundOperation,
        CancellationToken ct)
    {
        if (await operation.AuthorizeAsync(scope, ct).ConfigureAwait(false) is { } denied)
        {
            return (denied, null);
        }

        var bound = operation.BoundType is { } boundType
            ? model.FindEntity(boundType) ?? throw new InvalidOperationException($"{boundType.Name} is not registered in the API model.")
            : null;
        return bound is not null && await bound.AuthorizeAsync(boundOperation, scope, ct).ConfigureAwait(false) is { } boundDenied
            ? (boundDenied, bound)
            : (null, bound);
    }

    /// <summary>
    /// Wires the reads (and, inside a unit of work, the writes) of the API and the filtered sets into a context's state.
    /// </summary>
    /// <param name="model">The hook table.</param>
    /// <param name="scope">The invocation's scope.</param>
    /// <param name="state">The state of the context.</param>
    /// <returns>The caller and the sets wired in.</returns>
    internal static (UnitCaller Api, ApiQuerySource Query) Open(ApiModel model, OperationScope scope, OperationState state)
    {
        var api = new UnitCaller(model, scope, state);
        var query = new ApiQuerySource(model, scope, state);
        state.Api = api;
        state.Query = query;
        return (api, query);
    }

    /// <summary>
    /// Finds what a bound operation runs on, as <see cref="BoundTarget"/> describes; nothing for an unbound one.
    /// </summary>
    /// <param name="bound">The binding of the bound entity type, or <see langword="null"/>.</param>
    /// <param name="call">The call.</param>
    /// <param name="model">The hook table.</param>
    /// <param name="scope">The invocation's scope.</param>
    /// <param name="api">The caller the operation reads through.</param>
    /// <param name="ct">Signals cancellation.</param>
    /// <returns>The problem of a target that is missing or hidden, or the target.</returns>
    internal static Task<(Problem? Problem, object? Target)> FindTargetAsync(
        EntityBinding? bound,
        OperationCall call,
        ApiModel model,
        OperationScope scope,
        UnitCaller api,
        CancellationToken ct)
        => bound is null
            ? Task.FromResult<(Problem?, object?)>((null, null))
            : bound.Accept(new BoundTarget(call, model, scope, api, ct));

    /// <summary>
    /// Authorizes the read of every entity type <see cref="FunctionContext.Query"/> handed out.
    /// </summary>
    /// <param name="query">The sets of the context.</param>
    /// <param name="scope">The invocation's scope.</param>
    /// <param name="ct">Signals cancellation.</param>
    /// <returns>The first denial, or <see langword="null"/>.</returns>
    internal static async Task<Problem?> AuthorizeTouchedAsync(ApiQuerySource query, OperationScope scope, CancellationToken ct)
    {
        foreach (var touched in query.Touched())
        {
            if (await touched.AuthorizeAsync(Operation.Read, scope, ct).ConfigureAwait(false) is { } denied)
            {
                return denied;
            }
        }

        return null;
    }

    /// <summary>
    /// Authorizes the read of an operation's result entity type, for the shapes that have one.
    /// </summary>
    /// <param name="model">The hook table.</param>
    /// <param name="scope">The scope the result is read on, without the invocation.</param>
    /// <param name="operation">The operation.</param>
    /// <param name="ct">Signals cancellation.</param>
    /// <returns>The denial, or <see langword="null"/>; always <see langword="null"/> for a value result.</returns>
    /// <exception cref="InvalidOperationException">The result entity type is not registered in the API model.</exception>
    internal static async Task<Problem?> AuthorizeResultAsync(ApiModel model, OperationScope scope, OperationBinding operation, CancellationToken ct)
        => operation.Shape is ResultShape.Entity or ResultShape.EntityList
            ? await ResultBinding(model, operation).AuthorizeAsync(Operation.Read, scope, ct).ConfigureAwait(false)
            : null;

    /// <summary>
    /// Shapes what the body returned: a value is checked and returned as is, and an entity or a list of entities is
    /// read again through the filters, after the read of its type is authorized (unless the caller already did). With
    /// a <see cref="OperationCall.Selection"/> the entities are read once, projected by it, after the read of every
    /// type it reaches through a navigation is authorized and their filters are collected; a result without an entity
    /// (<see langword="null"/>, or an empty list) is answered as without the selection, and authorizes none of those
    /// types. A denial, or a problem thrown while preparing or reading, fails a function, and an action, which has
    /// committed, answers the entities read without the selection with that problem as
    /// <see cref="OperationOutcome.SelectionProblem"/>.
    /// </summary>
    /// <param name="model">The hook table.</param>
    /// <param name="scope">The scope to read on, without the invocation.</param>
    /// <param name="call">The call.</param>
    /// <param name="value">What the body returned.</param>
    /// <param name="resultAuthorized">
    /// Whether <see cref="AuthorizeResultAsync"/> already ran, as an action runs it before its commit.
    /// </param>
    /// <param name="ct">Signals cancellation.</param>
    /// <returns>
    /// The outcome, or the denial of the result type's read; for a function with a selection also the denial of a type
    /// the selection reaches, or the problem of its read.
    /// </returns>
    /// <exception cref="InvalidOperationException">
    /// A value carries an entity, or a list holds more entities than <see cref="OperationCall.ResultCap"/>; or the
    /// selection lacks a key property or reads tokens of a type without them.
    /// </exception>
    /// <exception cref="NotSupportedException">The selection names a member or a navigation the API does not expose.</exception>
    internal static async Task<ApiResult<OperationOutcome>> ShapeAsync(
        ApiModel model,
        OperationScope scope,
        OperationCall call,
        object? value,
        bool resultAuthorized,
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

        var binding = ResultBinding(model, operation);
        if (!resultAuthorized && await binding.AuthorizeAsync(Operation.Read, scope, ct).ConfigureAwait(false) is { } denied)
        {
            return ApiResult<OperationOutcome>.Failure(denied);
        }

        IReadOnlyList<object?> items;
        if (operation.Shape == ResultShape.Entity || value is null)
        {
            items = value is null ? [] : [value];
        }
        else
        {
            // A collection in memory is counted whole, so the message gives its size; a lazy sequence is read no further
            // than one past the cap, so the cap bounds the work, and its count in the message is that bound.
            var sequence = ((IEnumerable)value).Cast<object?>();
            items = value is ICollection or IReadOnlyCollection<object?>
                ? sequence.ToList()
                : [.. sequence.Take(call.ResultCap < int.MaxValue ? call.ResultCap + 1 : int.MaxValue)];
        }

        // Without an entity to read nothing is read with the selection, so the types it reaches are not authorized: a
        // null or empty result is answered as it is without one.
        if (call.Selection is not { } selection || items.All(item => item is null))
        {
            return ApiResult<OperationOutcome>.Success(await ReadAsync(null).ConfigureAwait(false));
        }

        Problem? problem;
        try
        {
            // The result type's own read is authorized above; the session authorizes the types the selection reaches.
            var session = new GuardSession(model, scope);
            ProjectionBuilder.Analyse(selection, session, [], model);
            problem = await session.PrepareAsync(ct).ConfigureAwait(false);
            if (problem is null)
            {
                return ApiResult<OperationOutcome>.Success(
                    await ReadAsync((selection, session, call.CollectionLimit)).ConfigureAwait(false));
            }
        }
        catch (OperationProblemException e)
        {
            problem = e.Problem;
        }

        // An action has committed, so it answers what it returned, read as without the selection, with the problem.
        return operation.Kind == OperationKind.Action
            ? ApiResult<OperationOutcome>.Success(await ReadAsync(null).ConfigureAwait(false) with { SelectionProblem = problem })
            : ApiResult<OperationOutcome>.Failure(problem);

        // An entity result is null when the filters hide it; a null list stays null.
        async Task<OperationOutcome> ReadAsync((EntitySelection Selection, GuardSession Session, int? CollectionLimit)? projection)
        {
            if (operation.Shape == ResultShape.Entity)
            {
                var read = items.Count == 0
                    ? []
                    : await binding.Accept(new Reread(model, items, scope, 1, operation.Name, asArray: false, projection, ct)).ConfigureAwait(false);
                return new OperationOutcome(read.Count == 0 ? null : read[0]);
            }

            return value is null
                ? new OperationOutcome(null)
                : new OperationOutcome(await binding
                    .Accept(new Reread(model, items, scope, call.ResultCap, operation.Name, operation.ResultType.IsArray, projection, ct))
                    .ConfigureAwait(false));
        }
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
        return await ShapeAsync(model, outerScope with { Invocation = null }, call, body.Value, resultAuthorized: false, ct).ConfigureAwait(false);
    }

    private static EntityBinding ResultBinding(ApiModel model, OperationBinding operation)
        => model.FindEntity(operation.ResultEntityType!)
            ?? throw new InvalidOperationException($"{operation.ResultEntityType!.Name} is not registered in the API model.");

    /// <summary>
    /// Finds what a bound operation runs on, with the bound entity type closed. For a function: the entity, located
    /// untracked by its key through the filters of its place with <see cref="Operation.Read"/>, or through the call's
    /// target, every place of its path filtered; or the collection, from the call's query or the whole set, started
    /// from the entity's query source for a function, filtered on the invocation's scope. For an action the same with
    /// <see cref="Operation.Update"/>, for the entity's place or the collection's last place, and the entity and the
    /// collection are tracked.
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
            var action = call.Operation.Kind == OperationKind.Action;
            var kind = action ? "action" : "function";
            var place = action ? Operation.Update : Operation.Read;
            if (call.Operation.Binding == BindingKind.Entity && call.Target is not null)
            {
                if (call.Target is not ApiQuery<T> addressed)
                {
                    throw new ArgumentException(
                        $"The target of {kind} {name} must be an ApiQuery<{typeof(T).Name}>, not a {call.Target.GetType().Name}.",
                        nameof(call));
                }

                // The query is rebuilt in this operation, its own place filtered for the locate's operation and every
                // place before it read, so that the path and the entity are checked together, in one query.
                var built = await addressed.On(api).AtPlace(place).BuildQueryAsync(ct).ConfigureAwait(false);
                if (!built.IsSuccess)
                {
                    return (built.Problem, null);
                }

                var notFound = call.TargetMissing
                    ?? new Problem(ProblemKind.NotFound, $"The {kind} {name} addresses no visible entity of '{binding.SetName}'.");
                var (missing, located) = await TargetLocator<T>
                    .LocateAsync(binding, built.Value, notFound, name, call.Expected, scope, model, ct, tracked: action)
                    .ConfigureAwait(false);
                return (missing, located);
            }

            if (call.Operation.Binding == BindingKind.Entity)
            {
                var key = call.Key
                    ?? throw new ArgumentException($"The {kind} {name} is bound to one entity of '{binding.SetName}'; the call needs its key.", nameof(call));
                var (problem, target) = await TargetLocator<T>
                    .LocateAsync(binding, key, call.Expected, call.Path, place, scope, model, ct, tracked: action)
                    .ConfigureAwait(false);
                return (problem, target);
            }

            switch (call.Collection)
            {
                case null:
                    // A function reads its collection from the entity's query source; an action's is located through the set.
                    var filtered = await binding
                        .FilteredAsync(() => binding.StartQuery(scope, topLevelRead: !action, ct), [], place, scope, ct)
                        .ConfigureAwait(false);
                    return (null, Track(filtered));
                case ApiQuery<T> collection:
                    var built = await collection.On(api).AtPlace(place).BuildQueryAsync(ct).ConfigureAwait(false);
                    return built.IsSuccess ? (null, Track(built.Value)) : (built.Problem, null);
                default:
                    throw new ArgumentException(
                        $"The collection of {kind} {name} must be an ApiQuery<{typeof(T).Name}>, not a {call.Collection.GetType().Name}.",
                        nameof(call));
            }
        }

        // An action's collection is tracked, so that what its body changes on the rows is saved as direct changes at
        // the commit; a function's stays untracked.
        private IQueryable<T> Track<T>(IQueryable<T> collection)
            where T : class
            => call.Operation.Kind == OperationKind.Action ? QueryOperators.AsTracking(collection) : collection;
    }

    /// <summary>
    /// Reads the entities an operation returned again, with the result's entity type closed: by their keys, untracked,
    /// through the root filters (<see cref="Operation.Read"/>), so that what an operation returns is what the database
    /// holds and the caller may see (<see cref="EntityReread{T}"/>).
    /// </summary>
    /// <param name="model">The hook table, whose configuration says which properties are hidden.</param>
    /// <param name="items">The entities the operation returned; only their keys are read.</param>
    /// <param name="scope">The scope to read in; its filters see its <see cref="OperationScope.Invocation"/>.</param>
    /// <param name="cap">The largest number of items that may be read again.</param>
    /// <param name="operationName">The name of the operation, for the message.</param>
    /// <param name="asArray">Whether to give the entities as an array of the entity type, for a result declared as one.</param>
    /// <param name="projection">The selection to read, its guard session and its collection limit; <see langword="null"/> to read whole entities.</param>
    /// <param name="ct">Signals cancellation.</param>
    private sealed class Reread(
        ApiModel model,
        IReadOnlyList<object?> items,
        OperationScope scope,
        int cap,
        string operationName,
        bool asArray,
        (EntitySelection Selection, GuardSession Session, int? CollectionLimit)? projection,
        CancellationToken ct)
        : IEntityBindingVisitor<Task<IReadOnlyList<object>>>
    {
        public Task<IReadOnlyList<object>> Visit<[DynamicallyAccessedMembers(Trimming.EntityMembers)] T>(EntityBinding<T> binding)
            where T : class
            => EntityReread<T>.RunAsync(binding, model, items, scope, cap, operationName, asArray, projection, ct);
    }
}
