using System.Diagnostics.CodeAnalysis;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.OData.UriParser;

namespace LittleMonkeyGene;

/// <summary>
/// Deletes an entity by key through the request's caller, so that the filters, the delete hooks and the core's
/// transaction apply, with the concurrency token the <c>If-Match</c> header gives. A body on the request is ignored.
/// </summary>
internal static class DeleteHandler
{
    /// <summary>
    /// Deletes the entity the request's path addresses and writes the response: <c>204</c>, or the problem that stopped
    /// the delete, which includes a key no visible entity has as <c>404</c>, whatever <c>If-Match</c> says, a stale
    /// ETag as <c>412</c> and a conflict with the database as <c>409</c>.
    /// </summary>
    /// <typeparam name="TContext">The database context whose entities the API exposes.</typeparam>
    /// <param name="request">The request, whose path is an entity set and a key.</param>
    /// <returns>A task that completes when the response is written.</returns>
    /// <exception cref="ODataRequestException">The request carries a query option, or its <c>If-Match</c> or <c>If-None-Match</c> header is refused.</exception>
    internal static Task DeleteAsync<[DynamicallyAccessedMembers(Trimming.ContextMembers)] TContext>(ODataRequest<TContext> request)
        where TContext : DbContext
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.Path is not [EntitySetSegment segment, KeySegment key])
        {
            throw new InvalidOperationException($"The path '{request.Http.Request.Path}' does not address an entity by key.");
        }

        ODataQueryOptions.RefuseAll(request.Http.Request, HttpMethods.Delete);
        var set = request.Schema.FindSet(segment.EntitySet)
            ?? throw new InvalidOperationException($"The entity set '{segment.Identifier}' has no descriptor.");
        var expected = ETags.Expected(request.Http.Request, request.Schema, set);
        return set.AcceptAsync(new Deleter<TContext>(request, key, expected));
    }

    /// <summary>
    /// Deletes the entity of <typeparamref name="T"/> with a key.
    /// </summary>
    /// <typeparam name="TContext">The database context whose entities the API exposes.</typeparam>
    /// <typeparam name="T">The entity type of the set.</typeparam>
    /// <param name="request">The request.</param>
    /// <param name="set">The set's descriptor.</param>
    /// <param name="key">The key, as parsed.</param>
    /// <param name="expected">The concurrency token from <c>If-Match</c>, or <see langword="null"/> for no check.</param>
    /// <returns>A task that completes when the response is written.</returns>
    internal static async Task DeleteAsync<[DynamicallyAccessedMembers(Trimming.ContextMembers)] TContext, [DynamicallyAccessedMembers(Trimming.EntityMembers)] T>(
        ODataRequest<TContext> request,
        ODataEntitySet<T> set,
        KeySegment key,
        ConcurrencyToken? expected)
        where TContext : DbContext
        where T : class
    {
        var http = request.Http;
        var result = await request.Caller.DeleteAsync<T>(request.Schema.KeyOf(set, key), expected, http.RequestAborted).ConfigureAwait(false);
        if (result.Problem is { } problem)
        {
            await ODataErrors.WriteProblemAsync(http, problem).ConfigureAwait(false);
            return;
        }

        ODataHeaders.SetVersion(http.Response);
        http.Response.StatusCode = StatusCodes.Status204NoContent;
    }

    /// <summary>
    /// Deletes at the set's entity type.
    /// </summary>
    private sealed class Deleter<[DynamicallyAccessedMembers(Trimming.ContextMembers)] TContext>(
        ODataRequest<TContext> request,
        KeySegment key,
        ConcurrencyToken? expected) : IODataSetVisitor
        where TContext : DbContext
    {
        public Task VisitAsync<[DynamicallyAccessedMembers(Trimming.EntityMembers)] T>(ODataEntitySet<T> set)
            where T : class
            => DeleteAsync(request, set, key, expected);
    }
}
