using System.ComponentModel;
using System.Diagnostics.CodeAnalysis;
using System.Security.Claims;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace LittleMonkeyGene;

/// <summary>
/// A caller of the in-process API: the user and the values passed with <see cref="With{TValue}"/>. It is immutable;
/// <see cref="With{TValue}"/> returns a new caller. Every terminal call of an operation started from it runs in a new
/// scope, which the caller context classes registered for these values fill.
/// </summary>
/// <typeparam name="TContext">The database context whose entities the API exposes.</typeparam>
public sealed class ApiCaller<[DynamicallyAccessedMembers(Trimming.ContextMembers)] TContext> : IApiCaller
    where TContext : DbContext
{
    private readonly OperationRunner<TContext> _runner;
    private readonly ClaimsPrincipal _user;
    private readonly (Type Type, object Value)[] _values;

    internal ApiCaller(OperationRunner<TContext> runner, ClaimsPrincipal user, (Type Type, object Value)[] values)
    {
        _runner = runner;
        _user = user;
        _values = values;
    }

    /// <inheritdoc/>
    ApiModel IApiCaller.Model => _runner.Model;

    /// <inheritdoc/>
    ILogger? IApiCaller.Logger => _runner.Logger;

    /// <summary>
    /// Adds a value that caller context classes turn into scoped state, such as the current tenant. Only the value
    /// and its static type are recorded; the classes registered for <typeparamref name="TValue"/> run when an
    /// operation runs, after those registered for the user, in the order of the chain.
    /// </summary>
    /// <typeparam name="TValue">The static type of the value, which selects the caller context classes.</typeparam>
    /// <param name="value">The value.</param>
    /// <returns>A new caller with the value added.</returns>
    /// <exception cref="InvalidOperationException">
    /// A value of the same static type was already added, or the value is a <see cref="ClaimsPrincipal"/>, which is
    /// passed with <see cref="IApi{TContext}.For"/>.
    /// </exception>
    public ApiCaller<TContext> With<TValue>(TValue value)
        where TValue : notnull
    {
        ArgumentNullException.ThrowIfNull(value);
        if (typeof(ClaimsPrincipal).IsAssignableFrom(typeof(TValue)))
        {
            throw new InvalidOperationException("The user is passed with For, not with With.");
        }

        if (_values.Any(v => v.Type == typeof(TValue)))
        {
            throw new InvalidOperationException($"A value of type {typeof(TValue).FullName} was already passed with With.");
        }

        return new ApiCaller<TContext>(_runner, _user, [.. _values, (typeof(TValue), value)]);
    }

    /// <summary>
    /// Starts a query at the entity set of <typeparamref name="T"/>. Nothing touches the database until a terminal call.
    /// </summary>
    /// <typeparam name="T">The entity type.</typeparam>
    /// <returns>An empty query description.</returns>
    /// <remarks>
    /// The entities read carry the defaults of the properties the API configuration hides. Never pass one to the
    /// context's <c>Update</c> and save: that stores the defaults over the values the database holds. Change it with
    /// <see cref="UpdateAsync"/> or <see cref="ReplaceAsync"/>, which keep them, or read it through the context
    /// itself when you change it directly.
    /// </remarks>
    public ApiQuery<T> Query<[DynamicallyAccessedMembers(Trimming.EntityMembers)] T>()
        where T : class
        => new(this, new QuerySource<T>.Root(nestedOnlyAllowed: false));

    /// <summary>
    /// Inserts one item into the entity set of <typeparamref name="T"/> as one operation, running the insert hooks of
    /// its entity type inside one transaction. The item must not carry related entities: set foreign keys instead.
    /// Owned entities are part of the item, and an empty collection is allowed.
    /// </summary>
    /// <typeparam name="T">The entity type.</typeparam>
    /// <param name="item">The item to insert.</param>
    /// <param name="cancellationToken">Signals cancellation of the operation.</param>
    /// <returns>
    /// The inserted item with its database-generated values; or the problem that stopped the insert, such as an
    /// entity type that is not exposed, an item carrying related entities, a denial or a rejection by a hook.
    /// </returns>
    /// <remarks>
    /// The item is the object inserted. A property the API configuration hides cannot be written: its value is replaced
    /// by the default before the hooks run, so that only a step sets it; the hooks, the after-commit ones included, see
    /// the value stored. Afterwards, and also when the insert is stopped, the item carries the default again; an item
    /// with hidden properties is then no longer tracked by the database context.
    /// Never pass the entity returned to the context's <c>Update</c> and save: that stores the defaults over the values
    /// the database holds. Change it with <see cref="UpdateAsync"/> or <see cref="ReplaceAsync"/>, which keep them.
    /// A graph the host loaded in the same database context may still hold the entity, since detaching does not clear
    /// navigations. <c>Update</c> of that graph would store the defaults; <c>Attach</c> stores nothing, but tracks the
    /// entity with the defaults, which later tracking reads and hooks in that context then get. Reload it instead.
    /// </remarks>
    /// <exception cref="InvalidOperationException">
    /// A required caller context class was not applied, or a value passed with <see cref="With{TValue}"/> has no
    /// caller context class; or the database context has pending changes, which the insert would save without hooks.
    /// </exception>
    /// <exception cref="ArgumentException">
    /// The item's runtime type, or a type between it and <typeparamref name="T"/>, has an entity registration of its
    /// own, whose hooks an insert as <typeparamref name="T"/> would skip.
    /// </exception>
    public async Task<ApiResult<T>> InsertAsync<T>(T item, CancellationToken cancellationToken = default)
        where T : class
    {
        ArgumentNullException.ThrowIfNull(item);
        _runner.Model.RequireOwnType(typeof(T), item, "insert");
        var result = await WriteAsync<T>(
            (binding, scope, ct) => binding.InsertAsync(item, scope, _runner.Logger, ct),
            cancellationToken).ConfigureAwait(false);
        return result.ToItem<T>();
    }

    /// <summary>
    /// Updates the entity of <typeparamref name="T"/> with the given key as one operation, running the update hooks of
    /// its entity type inside one transaction: the properties the changes set get their new values, the others keep
    /// the values the database holds. The entity is found through the filters, as a read finds it.
    /// </summary>
    /// <typeparam name="T">The entity type.</typeparam>
    /// <param name="key">The key value; for a composite key an <see cref="object"/> array in key order.</param>
    /// <param name="changes">Sets the properties to change, such as <c>c =&gt; c.Set(p =&gt; p.Price, 11)</c>.</param>
    /// <param name="expected">
    /// The concurrency token the entity was read with, or <see langword="null"/>: the update is refused with
    /// <see cref="ProblemKind.PreconditionFailed"/>, before any hook runs, when the entity no longer has it.
    /// </param>
    /// <param name="cancellationToken">Signals cancellation of the operation.</param>
    /// <returns>
    /// The updated entity with its concurrency token as committed; or the problem that stopped the update, such as an
    /// entity type that is not exposed, a key no visible entity has (<see cref="ProblemKind.NotFound"/>), a stale
    /// token, a denial or a rejection by a hook.
    /// </returns>
    /// <remarks>
    /// The hooks, the after-commit ones included, see every value of the entity. The entity returned carries the
    /// defaults of the properties the API configuration hides; an entity with hidden properties is then no longer
    /// tracked by the database context.
    /// Never pass the entity returned to the context's <c>Update</c> and save: that stores the defaults over the values
    /// the database holds. Change it with <see cref="UpdateAsync"/> or <see cref="ReplaceAsync"/>, which keep them.
    /// A graph the host loaded in the same database context may still hold the entity, since detaching does not clear
    /// navigations. <c>Update</c> of that graph would store the defaults; <c>Attach</c> stores nothing, but tracks the
    /// entity with the defaults, which later tracking reads and hooks in that context then get. Reload it instead.
    /// </remarks>
    /// <exception cref="InvalidOperationException">
    /// A required caller context class was not applied, or a value passed with <see cref="With{TValue}"/> has no
    /// caller context class; or the database context has pending changes, which the update would save without hooks.
    /// </exception>
    /// <exception cref="ArgumentException">
    /// A change does not name a property as a chain of members, or names one twice; the key does not match the
    /// entity's key in arity or type; or a token is expected of an entity type without concurrency tokens.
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
        return (await WriteAsync<T>(
            (binding, scope, ct) => binding.UpdateAsync(key, list.List, expected, scope, _runner.Logger, ct),
            cancellationToken).ConfigureAwait(false)).ToVersioned<T>();
    }

    /// <summary>
    /// Replaces the entity of <typeparamref name="T"/> that has the item's key as one operation, running the update
    /// hooks of its entity type inside one transaction: every property a caller may set gets the item's value; keys,
    /// generated values, concurrency tokens, shadow properties, owned collections and complex properties keep the
    /// values the database holds. The item itself is only read, never tracked.
    /// </summary>
    /// <typeparam name="T">The entity type.</typeparam>
    /// <param name="item">The item that holds the key and the new values.</param>
    /// <param name="expected">
    /// The concurrency token the entity was read with, or <see langword="null"/>: the replace is refused with
    /// <see cref="ProblemKind.PreconditionFailed"/>, before any hook runs, when the entity no longer has it.
    /// </param>
    /// <param name="cancellationToken">Signals cancellation of the operation.</param>
    /// <returns>
    /// The replaced entity with its concurrency token as committed; or the problem that stopped the replace, such as
    /// an entity type that is not exposed, a key no visible entity has, a stale token, a denial or a rejection by a hook.
    /// </returns>
    /// <remarks>
    /// A property the API configuration hides is not replaced: the entity keeps the value the database holds, which
    /// the hooks see. The entity returned carries its default; an entity with hidden properties is then no longer
    /// tracked by the database context.
    /// Never pass the entity returned to the context's <c>Update</c> and save: that stores the defaults over the values
    /// the database holds. Change it with <see cref="UpdateAsync"/> or <see cref="ReplaceAsync"/>, which keep them.
    /// A graph the host loaded in the same database context may still hold the entity, since detaching does not clear
    /// navigations. <c>Update</c> of that graph would store the defaults; <c>Attach</c> stores nothing, but tracks the
    /// entity with the defaults, which later tracking reads and hooks in that context then get. Reload it instead.
    /// </remarks>
    /// <exception cref="InvalidOperationException">
    /// A required caller context class was not applied, or a value passed with <see cref="With{TValue}"/> has no
    /// caller context class; or the database context has pending changes, which the replace would save without hooks.
    /// </exception>
    /// <exception cref="ArgumentException">
    /// The item's runtime type, or a type between it and <typeparamref name="T"/>, has an entity registration of its
    /// own, whose hooks a replace as <typeparamref name="T"/> would skip; or a token is expected of an entity type
    /// without concurrency tokens.
    /// </exception>
    public async Task<ApiResult<Versioned<T>>> ReplaceAsync<T>(
        T item,
        ConcurrencyToken? expected = null,
        CancellationToken cancellationToken = default)
        where T : class
    {
        ArgumentNullException.ThrowIfNull(item);
        _runner.Model.RequireOwnType(typeof(T), item, "replace");
        return (await WriteAsync<T>(
            (binding, scope, ct) => binding.ReplaceAsync(item, expected, scope, _runner.Logger, ct),
            cancellationToken).ConfigureAwait(false)).ToVersioned<T>();
    }

    /// <summary>
    /// Deletes the entity of <typeparamref name="T"/> with the given key as one operation, running the delete hooks of
    /// its entity type inside one transaction. A hook may take the delete over, as a soft delete does. The entity is
    /// found through the filters, as a read finds it.
    /// </summary>
    /// <typeparam name="T">The entity type.</typeparam>
    /// <param name="key">The key value; for a composite key an <see cref="object"/> array in key order.</param>
    /// <param name="expected">
    /// The concurrency token the entity was read with, or <see langword="null"/>: the delete is refused with
    /// <see cref="ProblemKind.PreconditionFailed"/>, before any hook runs, when the entity no longer has it.
    /// </param>
    /// <param name="cancellationToken">Signals cancellation of the operation.</param>
    /// <returns>
    /// A success; or the problem that stopped the delete, such as an entity type that is not exposed, a key no
    /// visible entity has (<see cref="ProblemKind.NotFound"/>), a stale token, a denial or a rejection by a hook.
    /// </returns>
    /// <exception cref="InvalidOperationException">
    /// A required caller context class was not applied, or a value passed with <see cref="With{TValue}"/> has no
    /// caller context class; or the database context has pending changes, which the delete would save without hooks.
    /// </exception>
    /// <exception cref="ArgumentException">
    /// The key does not match the entity's key in arity or type, or a token is expected of an entity type without
    /// concurrency tokens.
    /// </exception>
    public async Task<ApiResult> DeleteAsync<T>(
        object key,
        ConcurrencyToken? expected = null,
        CancellationToken cancellationToken = default)
        where T : class
    {
        ArgumentNullException.ThrowIfNull(key);
        var result = await WriteAsync<T>(
            (binding, scope, ct) => binding.DeleteAsync(key, expected, scope, _runner.Logger, ct),
            cancellationToken).ConfigureAwait(false);
        return result.ToDeleted();
    }

    /// <summary>
    /// Gives the concurrency token of an entity from its own properties, without touching the database, for an entity
    /// the caller holds, such as one read without <see cref="ApiQuery{T}.WithConcurrencyTokens"/>. The token is what
    /// the entity's properties hold now, not necessarily what the database holds. The first call in the application
    /// may create a database context, in a scope of its own, to read the Entity Framework Core model, which is then
    /// kept for the application's lifetime; no caller context class is applied to that scope.
    /// </summary>
    /// <typeparam name="T">
    /// The entity type of the set the token is for. The token holds the concurrency tokens of <typeparamref name="T"/>,
    /// declared on it or its base types, as a read and a write through that set give them, whatever the entity's own
    /// type.
    /// </typeparam>
    /// <param name="entity">The entity.</param>
    /// <returns>The token.</returns>
    /// <exception cref="ArgumentException">
    /// <typeparamref name="T"/> is not an entity type of the database context, or has no concurrency tokens.
    /// </exception>
    /// <exception cref="InvalidOperationException">
    /// A concurrency token of <typeparamref name="T"/> is a shadow property, which the entity does not carry; read the entity
    /// with <see cref="ApiQuery{T}.WithConcurrencyTokens"/> instead.
    /// </exception>
    public ConcurrencyToken ConcurrencyTokenOf<T>(T entity)
        where T : class
    {
        ArgumentNullException.ThrowIfNull(entity);
        return ConcurrencyTokens.TokenOf(_runner.EntityModel, entity, typeof(TContext).Name);
    }

    /// <inheritdoc/>
    Task<ApiResult<TResult>> IApiCaller.RunAsync<TResult>(
        Func<ApiModel, GuardSession, Problem?> analyse,
        Func<ApiModel, OperationScope, GuardSession, CancellationToken, Task<TResult>> execute,
        CancellationToken cancellationToken)
        => _runner.RunAsync(_user, _values, analyse, execute, cancellationToken);

    /// <inheritdoc/>
    Task<ApiResult<OperationOutcome>> IApiCaller.InvokeAsync(OperationCall call, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(call);
        return call.Operation.Kind == OperationKind.Function
            ? FunctionRunner.RunAsync(this, call, cancellationToken)
            : ActionRunner.RunAsync(this, call, cancellationToken);
    }

    /// <inheritdoc/>
    ApiQuery<T> IApiCaller.ReadAgain<[DynamicallyAccessedMembers(Trimming.EntityMembers)] T>()
        => new(this, new QuerySource<T>.Root(nestedOnlyAllowed: true));

    /// <inheritdoc/>
    ApiQuery<T> IApiCaller.Compose<[DynamicallyAccessedMembers(Trimming.EntityMembers)] T>(OperationCall call)
        => new(this, new QuerySource<T>.Invoked(call, nestedOnlyAllowed: true));

    /// <summary>
    /// Invokes a function or an action by name as one operation. The typed methods the LittleMonkeyGene generator
    /// writes per operation (<c>caller.CancelAsync(key, args)</c>) call this; call those instead.
    /// </summary>
    /// <typeparam name="TResult">The operation's result type.</typeparam>
    /// <param name="name">The name of the operation.</param>
    /// <param name="boundType">The entity type the operation is bound to, or <see langword="null"/> for an unbound one.</param>
    /// <param name="key">The key of the bound entity, for an operation bound to one entity; otherwise <see langword="null"/>.</param>
    /// <param name="entities">
    /// The collection an operation bound to an entity set runs on, an <see cref="ApiQuery{T}"/> of the bound type, or
    /// <see langword="null"/> for the whole set.
    /// </param>
    /// <param name="args">The arguments, of the operation's argument type.</param>
    /// <param name="cancellationToken">Signals cancellation of the operation.</param>
    /// <returns>
    /// The result: an entity re-read through the filters (<see langword="null"/> when they hide it), a list of re-read
    /// entities, a value, or <see cref="NoResult.Value"/>; or the problem that stopped the operation, such as an
    /// operation that is not registered, or one bound to a nested-only set called by key or without
    /// <paramref name="entities"/> (<see cref="ProblemKind.NotFound"/>).
    /// </returns>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public async Task<ApiResult<TResult>> InvokeOperationAsync<TResult>(
        string name,
        Type? boundType,
        object? key,
        object? entities,
        object args,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(name);
        ArgumentNullException.ThrowIfNull(args);
        if (_runner.Model.FindOperation(name, boundType) is not { } operation)
        {
            return ApiResult<TResult>.Failure(new Problem(ProblemKind.NotFound, NoOperation(name, boundType)));
        }

        var call = new OperationCall(operation, args) { Key = key, Collection = entities };
        if (call.RefuseTopLevelNestedOnly(_runner.Model) is { } refused)
        {
            return ApiResult<TResult>.Failure(refused);
        }

        var result = await ((IApiCaller)this).InvokeAsync(call, cancellationToken).ConfigureAwait(false);
        return result.IsSuccess
            ? ApiResult<TResult>.Success((TResult)result.Value.Value!)
            : ApiResult<TResult>.Failure(result.Problem!);
    }

    /// <summary>
    /// Starts a query over the result of a composable function, by name. The typed methods the LittleMonkeyGene
    /// generator writes per composable function (<c>caller.TopRatedProducts(args)</c>) call this; call those instead.
    /// </summary>
    /// <typeparam name="T">The entity type the function's query yields.</typeparam>
    /// <param name="name">The name of the function.</param>
    /// <param name="boundType">The entity type the function is bound to, or <see langword="null"/> for an unbound one.</param>
    /// <param name="key">The key of the bound entity, for a function bound to one entity; otherwise <see langword="null"/>.</param>
    /// <param name="args">The arguments, of the function's argument type.</param>
    /// <returns>
    /// The query description; nothing runs until a terminal call. A function bound to a nested-only set answers
    /// <see cref="ProblemKind.NotFound"/> there.
    /// </returns>
    /// <exception cref="InvalidOperationException">No function with that name and binding is registered.</exception>
    /// <exception cref="ArgumentException">The function does not return <see cref="IQueryable{T}"/> of <typeparamref name="T"/>.</exception>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public ApiQuery<T> ComposeOperation<[DynamicallyAccessedMembers(Trimming.EntityMembers)] T>(string name, Type? boundType, object? key, object args)
        where T : class
    {
        ArgumentException.ThrowIfNullOrEmpty(name);
        ArgumentNullException.ThrowIfNull(args);
        var operation = _runner.Model.FindOperation(name, boundType)
            ?? throw new InvalidOperationException(NoOperation(name, boundType));
        return new(this, new QuerySource<T>.Invoked(new OperationCall(operation, args) { Key = key }, nestedOnlyAllowed: false));
    }

    /// <summary>
    /// Enters the request scope of a caller created for a request, without running an operation: the caller becomes
    /// the scope's caller and its caller context classes are applied to the scope. Used by protocol adapters once per
    /// request, so that the request's own code sees the caller's scoped state (a tenant) before any operation runs.
    /// </summary>
    /// <param name="cancellationToken">Signals cancellation.</param>
    /// <returns>A task that completes when the classes are applied.</returns>
    /// <exception cref="InvalidOperationException">
    /// The caller does not run in a request scope; the scope serves another caller; a value has no caller context
    /// class; or a required caller context class was not applied.
    /// </exception>
    internal Task EnterAsync(CancellationToken cancellationToken) => _runner.EnterAsync(_user, _values, cancellationToken);

    private string NoOperation(string name, Type? boundType)
        => boundType is null
            ? $"There is no operation {name}."
            : $"There is no operation {name} bound to {_runner.Model.FindEntity(boundType)?.SetName ?? boundType.Name}.";

    // A write as one operation: an entity type that is not exposed, or exposed only through navigations, is not found;
    // otherwise the binding runs the write.
    // A write that the runner stops (a denial) and one its pipeline stops both come back as the result's problem.
    private async Task<WriteResult> WriteAsync<T>(
        Func<EntityBinding, OperationScope, CancellationToken, Task<WriteResult>> write,
        CancellationToken cancellationToken)
        where T : class
    {
        var result = await _runner.RunAsync(
            _user,
            _values,
            static (model, _) => model.FindEntity(typeof(T)) is not { NestedOnly: false }
                ? new Problem(ProblemKind.NotFound, $"There is no entity set of {typeof(T).Name}.")
                : null,
            (model, scope, _, ct) => write(model.FindEntity(typeof(T))!, scope, ct),
            cancellationToken).ConfigureAwait(false);
        return result.IsSuccess ? result.Value : new WriteResult(result.Problem, null);
    }
}
