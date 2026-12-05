using System.Diagnostics.CodeAnalysis;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.OData;
using Microsoft.OData.Edm;
using Microsoft.OData.UriParser;

namespace LittleMonkeyGene;

/// <summary>
/// Inserts an entity, read from an OData JSON body, through the request's caller, so that the insert hooks, the
/// item-only rule and the core's transaction apply. The new entity is then read back by key through the API, so that
/// the response holds only what the caller may see, with its ETag when the set has concurrency tokens.
/// </summary>
internal static class InsertHandler
{
    private const string EntityIdHeader = "OData-EntityId";
    private const string PreferenceAppliedHeader = "Preference-Applied";
    private const string ReturnMinimal = "return=minimal";

    /// <summary>
    /// Inserts into the entity set the request's path addresses and writes the response: <c>201</c> with the new
    /// entity, <c>201</c> without a body when the caller cannot see it or reading it back fails (logged),
    /// <c>204</c> for <c>Prefer: return=minimal</c>, or the problem that stopped the insert, which includes a
    /// conflict with the database as <c>409</c>.
    /// </summary>
    /// <typeparam name="TContext">The database context whose entities the API exposes.</typeparam>
    /// <param name="request">The request, whose path is an entity set.</param>
    /// <returns>A task that completes when the response is written.</returns>
    /// <exception cref="ODataRequestException">The path, a query option or the body is not supported, or the body is not OData JSON.</exception>
    internal static Task InsertAsync<[DynamicallyAccessedMembers(Trimming.ContextMembers)] TContext>(ODataRequest<TContext> request)
        where TContext : DbContext
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.Path is not [EntitySetSegment segment])
        {
            throw ODataRequestException.BadRequest($"The path '{request.Http.Request.Path}' is not supported for POST; only an entity set accepts inserts.");
        }

        ODataQueryOptions.RefuseAll(request.Http.Request, HttpMethods.Post);

        var set = request.Schema.FindSet(segment.EntitySet)
            ?? throw new InvalidOperationException($"The entity set '{segment.Identifier}' has no descriptor.");
        return set.AcceptAsync(new Inserter<TContext>(request, segment.EntitySet));
    }

    /// <summary>
    /// Inserts an entity of <typeparamref name="T"/> read from the body.
    /// </summary>
    /// <typeparam name="TContext">The database context whose entities the API exposes.</typeparam>
    /// <typeparam name="T">The entity type of the set.</typeparam>
    /// <param name="request">The request.</param>
    /// <param name="set">The set's descriptor.</param>
    /// <param name="edmSet">The set in the EDM model.</param>
    /// <returns>A task that completes when the response is written.</returns>
    internal static async Task InsertAsync<[DynamicallyAccessedMembers(Trimming.ContextMembers)] TContext, [DynamicallyAccessedMembers(Trimming.EntityMembers)] T>(
        ODataRequest<TContext> request,
        ODataEntitySet<T> set,
        IEdmEntitySet edmSet)
        where TContext : DbContext
        where T : class
    {
        // Refused before the body is read, so that the answer does not depend on the body.
        if (set.Create is null)
        {
            throw set.CannotCreate();
        }

        var http = request.Http;
        var item = await ResourceReader.ReadAsync(http, request.Schema, set, edmSet, request.Options.MaxBodySize).ConfigureAwait(false);
        var result = await request.Caller.InsertAsync(item, http.RequestAborted).ConfigureAwait(false);
        if (result.Problem is { } problem)
        {
            await ODataErrors.WriteProblemAsync(http, problem).ConfigureAwait(false);
            return;
        }

        var key = Key(set, edmSet, result.Value);
        var path = new ODataPath(new EntitySetSegment(edmSet), key);
        var uri = new ODataUri { ServiceRoot = request.Parser.ServiceRoot, Path = path };
        var location = uri.BuildUri(ODataUrlKeyDelimiter.Parentheses).AbsoluteUri;
        void Headers(HttpResponse response)
        {
            response.Headers.Location = location;
            response.Headers[EntityIdHeader] = location;
            ODataHeaders.SetVersion(response);
        }

        Headers(http.Response);
        if (new ODataHttpRequestMessage(http.Request).PreferHeader().ReturnContent == false)
        {
            http.Response.Headers[PreferenceAppliedHeader] = ReturnMinimal;
            http.Response.StatusCode = StatusCodes.Status204NoContent;
            return;
        }

        // The insert has committed, so an entity the caller cannot see, or one that cannot be read back, is answered
        // with 201, its location and no body.
        await ReadBack.WriteAsync(
            request,
            set,
            edmSet,
            key,
            uri,
            new ReadBack.Answer(
                StatusCodes.Status201Created,
                StatusCodes.Status201Created,
                Headers,
                e => ODataLog.ReadBackFailed(request.Logger, e, set.Name, location))).ConfigureAwait(false);
    }

    private static KeySegment Key<T>(ODataEntitySet<T> set, IEdmEntitySet edmSet, T item)
        where T : class
    {
        var entityType = edmSet.EntityType;
        var parts = new List<KeyValuePair<string, object>>();
        foreach (var property in entityType.Key())
        {
            var descriptor = set.FindProperty(property.Name)
                ?? throw new InvalidOperationException($"The key property '{property.Name}' of '{set.Name}' has no descriptor.");
            var value = ResourceWriter.Value(descriptor.Get(item))
                ?? throw new InvalidOperationException($"The key property '{property.Name}' of the new entity of '{set.Name}' is null.");
            parts.Add(KeyValuePair.Create(property.Name, value));
        }

        return new KeySegment(parts, entityType, edmSet);
    }

    /// <summary>
    /// Inserts at the set's entity type.
    /// </summary>
    private sealed class Inserter<[DynamicallyAccessedMembers(Trimming.ContextMembers)] TContext>(
        ODataRequest<TContext> request,
        IEdmEntitySet edmSet) : IODataSetVisitor
        where TContext : DbContext
    {
        public Task VisitAsync<[DynamicallyAccessedMembers(Trimming.EntityMembers)] T>(ODataEntitySet<T> set)
            where T : class
            => InsertAsync(request, set, edmSet);
    }
}
