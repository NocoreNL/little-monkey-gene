using System.Diagnostics.CodeAnalysis;
using HotChocolate.AspNetCore;
using HotChocolate.Execution;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;

namespace LittleMonkeyGene;

/// <summary>
/// Gives every GraphQL request over HTTP its <see cref="GraphQLRequestState"/>, built once per HTTP request, after Hot
/// Chocolate's defaults (the request's services, <see cref="HttpContext"/> and user). Building it applies the caller
/// context classes to the request's scope before any field runs.
/// </summary>
/// <typeparam name="TContext">The database context whose entities the API exposes.</typeparam>
/// <param name="service">The adapter's service.</param>
internal sealed class GraphQLRequestInterceptor<[DynamicallyAccessedMembers(Trimming.ContextMembers)] TContext>(
    GraphQLService<TContext> service)
    : DefaultHttpRequestInterceptor
    where TContext : DbContext
{
    /// <inheritdoc/>
    public override async ValueTask OnCreateAsync(
        HttpContext context,
        IRequestExecutor requestExecutor,
        OperationRequestBuilder requestBuilder,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(requestBuilder);
        await base.OnCreateAsync(context, requestExecutor, requestBuilder, cancellationToken).ConfigureAwait(false);
        var state = await GraphQLRequestState.ForAsync(service, context, cancellationToken).ConfigureAwait(false);
        requestBuilder.SetGlobalState(GraphQLRequestState.Key, state);
    }
}
