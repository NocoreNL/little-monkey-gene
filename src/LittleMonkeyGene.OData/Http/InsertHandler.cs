using Microsoft.AspNetCore.Http;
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

    /// <summary>
    /// Inserts into the entity set the request's path addresses and writes the response: <c>201</c> with the new
    /// entity, <c>201</c> without a body when the caller cannot see it or reading it back fails (logged),
    /// <c>204</c> for <c>Prefer: return=minimal</c>, or the problem that stopped the insert, which includes a
    /// conflict with the database as <c>409</c>.
    /// </summary>
    /// <param name="request">The request, whose path is an entity set.</param>
    /// <returns>A task that completes when the response is written.</returns>
    /// <exception cref="ODataRequestException">The path, a query option or the body is not supported, or the body is not OData JSON.</exception>
    internal static Task InsertAsync(ODataRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.Path is not [EntitySetSegment segment])
        {
            throw ODataRequestException.BadRequest($"The path '{request.Http.Request.Path}' is not supported for POST; only an entity set accepts inserts.");
        }

        ODataQueryOptions.RefuseAll(request.Http.Request, HttpMethods.Post);

        var set = request.Schema.FindSet(segment.EntitySet)
            ?? throw new InvalidOperationException($"The entity set '{segment.Identifier}' has no descriptor.");
        return InsertAsync(request, set, segment.EntitySet);
    }

    /// <summary>
    /// Inserts an entity of the set read from the body: the set's factory creates it, the body's values are written to
    /// it, and the set inserts it through the request's caller.
    /// </summary>
    /// <param name="request">The request.</param>
    /// <param name="set">The set's descriptor.</param>
    /// <param name="edmSet">The set in the EDM model.</param>
    /// <returns>A task that completes when the response is written.</returns>
    private static async Task InsertAsync(ODataRequest request, EntitySet set, IEdmEntitySet edmSet)
    {
        // Refused before the body is read, so that the answer does not depend on the body.
        if (!set.CanCreate)
        {
            throw ODataRequestException.CannotCreate(set);
        }

        var http = request.Http;
        var values = await ResourceReader.ReadValuesAsync(http, request.Schema, set, edmSet, request.Options.MaxBodySize, update: false).ConfigureAwait(false);
        var result = await set.InsertAsync(request.Caller, set.CreateItem(values), http.RequestAborted).ConfigureAwait(false);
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
            ODataHeaders.SetPreferenceApplied(http.Response, ODataHeaders.ReturnMinimal);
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

    /// <summary>
    /// Makes the key of the new entity, its parts in the order of the EDM key, which is that of the EF Core primary key.
    /// </summary>
    /// <param name="set">The set's descriptor, whose getters read the key.</param>
    /// <param name="edmSet">The set in the EDM model, whose entity type gives the key.</param>
    /// <param name="item">The new entity, as the insert gave it back.</param>
    /// <returns>The key, for the new entity's location.</returns>
    /// <exception cref="InvalidOperationException">A key property has no descriptor, or its value is null.</exception>
    private static KeySegment Key(EntitySet set, IEdmEntitySet edmSet, object item)
    {
        var entityType = edmSet.EntityType;
        var parts = new List<KeyValuePair<string, object>>();
        foreach (var property in entityType.Key())
        {
            var descriptor = set.Descriptor(property.Name)
                ?? throw new InvalidOperationException($"The key property '{property.Name}' of '{set.Name}' has no descriptor.");
            var value = ResourceWriter.Value(descriptor.GetValue(item))
                ?? throw new InvalidOperationException($"The key property '{property.Name}' of the new entity of '{set.Name}' is null.");
            parts.Add(KeyValuePair.Create(property.Name, value));
        }

        return new KeySegment(parts, entityType, edmSet);
    }
}
