using System.Diagnostics.CodeAnalysis;
using System.Security.Claims;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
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
    public ApiQuery<T> Query<[DynamicallyAccessedMembers(Trimming.EntityMembers)] T>()
        where T : class
        => new(this, new QuerySource<T>.Root());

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
        _runner.Model.RequireInsertedAsOwnType(typeof(T), item);
        var result = await _runner.RunAsync(
            _user,
            _values,
            static (model, _) => model.FindEntity(typeof(T)) is null
                ? new Problem(ProblemKind.NotFound, $"There is no entity set of {typeof(T).Name}.")
                : null,
            (model, scope, _, ct) => model.FindEntity(typeof(T))!.InsertAsync(
                item,
                scope,
                scope.Services.GetService<ILogger<ApiPipeline>>(),
                ct),
            cancellationToken).ConfigureAwait(false);
        if (!result.IsSuccess)
        {
            return ApiResult<T>.Failure(result.Problem!);
        }

        return result.Value.Problem is { } problem
            ? ApiResult<T>.Failure(problem)
            : ApiResult<T>.Success((T)result.Value.Item!);
    }

    /// <inheritdoc/>
    Task<ApiResult<TResult>> IApiCaller.RunAsync<TResult>(
        Func<ApiModel, GuardSession, Problem?> analyse,
        Func<ApiModel, OperationScope, GuardSession, CancellationToken, Task<TResult>> execute,
        CancellationToken cancellationToken)
        => _runner.RunAsync(_user, _values, analyse, execute, cancellationToken);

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
}
