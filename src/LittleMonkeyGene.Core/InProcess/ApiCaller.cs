using System.Diagnostics.CodeAnalysis;
using System.Security.Claims;
using Microsoft.EntityFrameworkCore;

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

    /// <inheritdoc/>
    Task<ApiResult<TResult>> IApiCaller.RunAsync<TResult>(
        Func<ApiModel, GuardSession, Problem?> analyse,
        Func<ApiModel, OperationScope, GuardSession, CancellationToken, Task<TResult>> execute,
        CancellationToken cancellationToken)
        => _runner.RunAsync(_user, _values, analyse, execute, cancellationToken);
}
