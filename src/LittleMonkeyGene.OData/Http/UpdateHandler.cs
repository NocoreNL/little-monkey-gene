using Microsoft.AspNetCore.Http;
using Microsoft.OData;
using Microsoft.OData.Edm;
using Microsoft.OData.UriParser;

namespace LittleMonkeyGene;

/// <summary>
/// Updates an entity by key, with the properties an OData JSON body gives, through the request's caller, so that the
/// filters, the update hooks and the core's transaction apply, with the concurrency token the <c>If-Match</c> header
/// gives. With <c>Prefer: return=representation</c> the entity is read back through the API, so that the response holds
/// only what the caller may see.
/// </summary>
internal static class UpdateHandler
{
    /// <summary>
    /// Updates the entity the request's path addresses and writes the response: <c>204</c> with its new ETag (and
    /// <c>Preference-Applied: return=minimal</c> for <c>Prefer: return=minimal</c>), <c>200</c> with the entity for
    /// <c>Prefer: return=representation</c> (<c>204</c> when the caller can no longer see it or reading it back fails,
    /// which is logged), or the problem that stopped the update, which includes a key no visible entity has as
    /// <c>404</c> (<c>412</c> with <c>If-Match: *</c>), a stale ETag as <c>412</c> and a conflict with the database as
    /// <c>409</c>.
    /// </summary>
    /// <param name="request">The request, whose path is an entity set and a key.</param>
    /// <param name="replace">
    /// Whether the body replaces the entity (<c>PUT</c>); <see langword="false"/> changes only the properties the body
    /// gives (<c>PATCH</c>).
    /// </param>
    /// <returns>A task that completes when the response is written.</returns>
    /// <exception cref="ODataRequestException">
    /// The request carries a query option, its <c>If-Match</c> or <c>If-None-Match</c> header is refused, or its body is
    /// not OData JSON or gives a value that is not allowed.
    /// </exception>
    internal static Task UpdateAsync(ODataRequest request, bool replace)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.Path is not [EntitySetSegment segment, KeySegment key])
        {
            throw new InvalidOperationException($"The path '{request.Http.Request.Path}' does not address an entity by key.");
        }

        ODataQueryOptions.RefuseAll(request.Http.Request, request.Http.Request.Method);
        var set = request.Schema.FindSet(segment.EntitySet)
            ?? throw new InvalidOperationException($"The entity set '{segment.Identifier}' has no descriptor.");
        var expected = ETags.Expected(request.Http.Request, request.Schema, set);
        return UpdateAsync(request, set, segment.EntitySet, key, expected, replace);
    }

    /// <summary>
    /// Updates the entity of the set with a key, with the properties the body gives, through the set and the request's
    /// caller. The key is checked before the body is read, so that a bad key is <c>400</c> whatever the body holds.
    /// </summary>
    /// <param name="request">The request.</param>
    /// <param name="set">The set's descriptor.</param>
    /// <param name="edmSet">The set in the EDM model.</param>
    /// <param name="key">The key, as parsed.</param>
    /// <param name="expected">The precondition <c>If-Match</c> sets.</param>
    /// <param name="replace">Whether the exposed properties the body leaves out are reset to their defaults.</param>
    /// <returns>A task that completes when the response is written.</returns>
    private static async Task UpdateAsync(
        ODataRequest request,
        EntitySet set,
        IEdmEntitySet edmSet,
        KeySegment key,
        IfMatch expected,
        bool replace)
    {
        var http = request.Http;
        var schema = request.Schema;
        var clrKey = schema.KeyOf(set, key);
        var values = await ResourceReader.ReadValuesAsync(http, schema, set, edmSet, request.Options.MaxBodySize, update: true).ConfigureAwait(false);
        var changes = values.Select(v => (v.Property.Name, v.Value)).ToList();
        if (replace)
        {
            AddDefaults(schema, set, edmSet, changes);
        }

        var result = await set.UpdateAsync(
            request.Caller,
            clrKey,
            [.. changes.Select(c => new PropertyChange([c.Name], c.Value))],
            expected.Token,
            http.RequestAborted).ConfigureAwait(false);
        if (result.Problem is { } problem)
        {
            await ODataErrors.WriteProblemAsync(http, expected.Answer(problem)).ConfigureAwait(false);
            return;
        }

        var token = result.Value.Token;
        void Headers(HttpResponse response)
        {
            ODataHeaders.SetVersion(response);
            if (token is not null)
            {
                response.Headers.ETag = ETags.Format(token);
            }
        }

        Headers(http.Response);
        var returnContent = new ODataHttpRequestMessage(http.Request).PreferHeader().ReturnContent;
        if (returnContent != true)
        {
            if (returnContent == false)
            {
                ODataHeaders.SetPreferenceApplied(http.Response, ODataHeaders.ReturnMinimal);
            }

            http.Response.StatusCode = StatusCodes.Status204NoContent;
            return;
        }

        // The update has committed, so an entity the caller can no longer see, or one that cannot be read back, is
        // answered with 204 and the new ETag.
        var uri = new ODataUri { ServiceRoot = request.Parser.ServiceRoot, Path = request.Path };
        await ReadBack.WriteAsync(
            request,
            set,
            edmSet,
            key,
            uri,
            new ReadBack.Answer(
                StatusCodes.Status200OK,
                StatusCodes.Status204NoContent,
                Headers,
                e => ODataLog.UpdateReadBackFailed(request.Logger, e, set.Name, uri.BuildUri(ODataUrlKeyDelimiter.Parentheses).AbsoluteUri),
                ODataHeaders.ReturnRepresentation)).ConfigureAwait(false);
    }

    /// <summary>
    /// Adds, for a <c>PUT</c>, every exposed property the body left out that an update takes: <see langword="null"/>
    /// for one whose EDM type is nullable, <c>default</c> for a value type. Keys, concurrency tokens, generated properties
    /// (database defaults and values generated on update included) and properties without a setter keep their values,
    /// as do those OData does not expose.
    /// </summary>
    private static void AddDefaults(ODataSchema schema, EntitySet set, IEdmEntitySet edmSet, List<(string Name, object? Value)> changes)
    {
        var given = changes.Select(c => c.Name).ToHashSet(StringComparer.Ordinal);
        foreach (var property in schema.UpdatableProperties(set))
        {
            var name = property.Name;
            if (given.Contains(name))
            {
                continue;
            }

            if (edmSet.EntityType.FindProperty(name) is { Type.IsNullable: true })
            {
                changes.Add((name, null));
            }
            else if (property.IsValueType)
            {
                changes.Add((name, property.DefaultValue));
            }
            else
            {
                throw ODataRequestException.BadRequest($"The property '{name}' cannot be left out of a PUT: it has no default.");
            }
        }
    }
}
