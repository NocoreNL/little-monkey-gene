using System.Diagnostics.CodeAnalysis;
using HotChocolate.AspNetCore.Extensions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace LittleMonkeyGene;

/// <summary>
/// Maps the GraphQL endpoint.
/// </summary>
public static class GraphQLApiEndpointRouteBuilderExtensions
{
    /// <summary>
    /// Serves the GraphQL schema of <typeparamref name="TContext"/> at <paramref name="path"/>, with Hot Chocolate's
    /// Nitro tool off. The schema is the Hot Chocolate schema
    /// <see cref="GraphQLApiServiceCollectionExtensions.AddGraphQLApi{TContext}(IServiceCollection, Action{GraphQLOptions})"/> registers, named after the context's
    /// namespace and generated name with double underscores for dots, such as <c>Shop__Data__ShopContext</c>. Every HTTP request gets one caller, built when the request arrives from the request's user and
    /// the values <paramref name="values"/> adds, and every operation of the request runs for it in the request's
    /// scope.
    /// </summary>
    /// <typeparam name="TContext">The database context whose entities the API exposes.</typeparam>
    /// <param name="endpoints">The endpoints of the application.</param>
    /// <param name="path">The literal path, such as <c>graphql</c>.</param>
    /// <param name="values">
    /// Adds, per request, the values for the caller context classes, such as the tenant, taken from the request it is
    /// given; the user is always <see cref="HttpContext.User"/>. A <see cref="GraphQLBadRequestException"/> it throws
    /// fails every field that needs the caller with <c>INVALID_ARGUMENT</c> and the exception's message; any other
    /// exception is logged and fails them with <c>INTERNAL</c>. A required class without a value fails every data
    /// field with <c>INTERNAL</c>.
    /// </param>
    /// <returns>
    /// The endpoint's convention builder, so that the host can add authorization, rate limiting or CORS, or turn the
    /// Nitro tool on with <c>WithOptions</c>.
    /// </returns>
    /// <exception cref="InvalidOperationException">
    /// The generated <c>Add{Context}GraphQL</c> was not called, or the endpoint is already mapped.
    /// </exception>
    public static GraphQLEndpointConventionBuilder MapGraphQLApi<[DynamicallyAccessedMembers(Trimming.ContextMembers)] TContext>(
        this IEndpointRouteBuilder endpoints,
        string path,
        Action<HttpContext, CallerValues<TContext>>? values = null)
        where TContext : DbContext
    {
        ArgumentNullException.ThrowIfNull(endpoints);
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        var trimmed = path.Trim('/');
        if (trimmed.Length == 0)
        {
            throw new ArgumentException("The path must name at least one path segment.", nameof(path));
        }

        if (trimmed.Contains('{', StringComparison.Ordinal))
        {
            throw new ArgumentException("The path must be literal; route parameters are not supported.", nameof(path));
        }

        var service = endpoints.ServiceProvider.GetService<GraphQLService<TContext>>()
            ?? throw new InvalidOperationException(
                $"Call the generated Add{GeneratedNames.Of(typeof(TContext))}GraphQL() on the services before MapGraphQLApi.");
        service.Map(values);
        return endpoints
            .MapGraphQL("/" + trimmed, GraphQLService<TContext>.SchemaName)
            .WithOptions(static o => o.Tool.Enable = false);
    }
}
