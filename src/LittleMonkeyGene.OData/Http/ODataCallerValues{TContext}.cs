using System.Security.Claims;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;

namespace LittleMonkeyGene;

/// <summary>
/// Collects, for one request, the values the caller context classes turn into scoped state, such as the current
/// tenant. The host fills it in the <c>values</c> callback of
/// <see cref="ODataEndpointRouteBuilderExtensions.MapOData{TContext}"/>; the user is always
/// <see cref="HttpContext.User"/> and cannot be passed here. The OData generator adds a typed <c>Add</c> per value
/// type of the project's caller context classes; like <see cref="ApiCaller{TContext}"/>, the type is generic in the
/// context so that the overloads of two contexts do not collide.
/// </summary>
/// <typeparam name="TContext">The database context whose entities the API exposes.</typeparam>
public sealed class ODataCallerValues<TContext>
    where TContext : DbContext
{
    private readonly List<(Type Type, object Value)> _values = [];

    /// <summary>
    /// Initializes a new instance of the <see cref="ODataCallerValues{TContext}"/> class.
    /// </summary>
    /// <param name="http">The request.</param>
    internal ODataCallerValues(HttpContext http)
    {
        ArgumentNullException.ThrowIfNull(http);
        Http = http;
    }

    /// <summary>
    /// Gets the request, from which the values are taken.
    /// </summary>
    public HttpContext Http { get; }

    /// <summary>
    /// Gets the values added, with their static types, in the order they were added.
    /// </summary>
    internal IReadOnlyList<(Type Type, object Value)> Values => _values;

    /// <summary>
    /// Adds a value for the caller context classes registered for <typeparamref name="TValue"/>, with the same rules
    /// as <see cref="ApiCaller{TContext}.With{TValue}"/>. Prefer the generated <c>Add</c> overloads, which accept
    /// only the value types the project's caller context classes take.
    /// </summary>
    /// <typeparam name="TValue">The static type of the value, which selects the caller context classes.</typeparam>
    /// <param name="value">The value.</param>
    /// <returns>This instance, for chaining.</returns>
    /// <exception cref="InvalidOperationException">
    /// A value of the same static type was already added, or the value is a <see cref="ClaimsPrincipal"/>; the user
    /// is always the request's.
    /// </exception>
    public ODataCallerValues<TContext> With<TValue>(TValue value)
        where TValue : notnull
    {
        ArgumentNullException.ThrowIfNull(value);
        if (typeof(ClaimsPrincipal).IsAssignableFrom(typeof(TValue)) || value is ClaimsPrincipal)
        {
            throw new InvalidOperationException("The user is always the request's user; it cannot be passed as a value.");
        }

        if (_values.Exists(v => v.Type == typeof(TValue)))
        {
            throw new InvalidOperationException($"A value of type {typeof(TValue).FullName} was already added.");
        }

        _values.Add((typeof(TValue), value));
        return this;
    }
}
