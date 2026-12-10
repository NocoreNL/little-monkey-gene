using System.Diagnostics.CodeAnalysis;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace LittleMonkeyGene;

/// <summary>
/// Maps the OData endpoints.
/// </summary>
public static class ODataEndpointRouteBuilderExtensions
{
    /// <summary>
    /// Serves <typeparamref name="TContext"/> as an OData service at <paramref name="prefix"/>: the service document,
    /// <c>$metadata</c>, the OpenAPI document at <c>$openapi</c> (see <see cref="ODataOptions.OpenApiEnabled"/>), and the
    /// entity sets, all through one catch-all route for <c>GET</c>, <c>POST</c>, <c>PATCH</c>,
    /// <c>PUT</c> and <c>DELETE</c>. Every operation runs in the request's scope as the request's user, with the values
    /// <paramref name="values"/> adds. Reads follow navigation paths of any length, such as
    /// <c>/Branches(1)/Accounts(1)/Postings</c>, up to <see cref="ODataOptions.MaxPathNavigations"/>; the filters apply
    /// at every place of the path, and a missing or hidden entity anywhere on it is <c>404</c>. Writes address an entity
    /// set or an entity by key only.
    /// </summary>
    /// <typeparam name="TContext">The database context whose entities the API exposes.</typeparam>
    /// <param name="endpoints">The endpoints of the application.</param>
    /// <param name="prefix">The literal route prefix, such as <c>odata</c>.</param>
    /// <param name="values">
    /// Adds, per request, the values for the caller context classes, such as the tenant, taken from the request it is
    /// given; the user is always <see cref="HttpContext.User"/>. A required class without a value makes every data
    /// request fail with <c>500</c>.
    /// </param>
    /// <param name="configure">Changes the limits and defaults.</param>
    /// <returns>The route group, so that the host can add authorization, rate limiting or CORS to the whole service.</returns>
    /// <exception cref="InvalidOperationException">
    /// <see cref="ODataServiceCollectionExtensions.AddOData{TContext}(Microsoft.Extensions.DependencyInjection.IServiceCollection)"/>
    /// was not called, or the generated <c>Add{Context}Api</c> was not.
    /// </exception>
    public static RouteGroupBuilder MapOData<[DynamicallyAccessedMembers(Trimming.ContextMembers)] TContext>(
        this IEndpointRouteBuilder endpoints,
        string prefix,
        Action<HttpContext, CallerValues<TContext>>? values = null,
        Action<ODataOptions>? configure = null)
        where TContext : DbContext
    {
        ArgumentNullException.ThrowIfNull(endpoints);
        ArgumentException.ThrowIfNullOrWhiteSpace(prefix);
        var trimmed = prefix.Trim('/');
        if (trimmed.Length == 0)
        {
            throw new ArgumentException("The prefix must name at least one path segment.", nameof(prefix));
        }

        if (trimmed.Contains('{', StringComparison.Ordinal))
        {
            throw new ArgumentException("The prefix must be literal; route parameters are not supported.", nameof(prefix));
        }

        var service = endpoints.ServiceProvider.GetService<ODataService<TContext>>()
            ?? throw new InvalidOperationException($"Call AddOData<{typeof(TContext).Name}> on the services before MapOData.");
        var options = new ODataOptions();
        configure?.Invoke(options);
        options.Validate();

        var handler = new ODataRequestHandler<TContext>(service, trimmed, values, options);
        var group = endpoints.MapGroup(trimmed);
        group.MapMethods("{**path}", [HttpMethods.Get, HttpMethods.Post, HttpMethods.Patch, HttpMethods.Put, HttpMethods.Delete], new RequestDelegate(handler.HandleAsync));
        return group;
    }
}
