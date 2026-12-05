using System.Collections;
using System.Diagnostics.CodeAnalysis;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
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
    private const string PreferenceAppliedHeader = "Preference-Applied";
    private const string ReturnRepresentation = "return=representation";

    /// <summary>
    /// Updates the entity the request's path addresses and writes the response: <c>204</c> with its new ETag,
    /// <c>200</c> with the entity for <c>Prefer: return=representation</c> (<c>204</c> when the caller can no longer
    /// see it or reading it back fails, which is logged), or the problem that stopped the update, which includes a key
    /// no visible entity has as <c>404</c>, whatever <c>If-Match</c> says, a stale ETag as <c>412</c> and a conflict with
    /// the database as <c>409</c>.
    /// </summary>
    /// <typeparam name="TContext">The database context whose entities the API exposes.</typeparam>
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
    internal static Task UpdateAsync<[DynamicallyAccessedMembers(Trimming.ContextMembers)] TContext>(ODataRequest<TContext> request, bool replace)
        where TContext : DbContext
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
        return set.AcceptAsync(new Updater<TContext>(request, segment.EntitySet, key, expected, replace));
    }

    /// <summary>
    /// Updates the entity of <typeparamref name="T"/> with a key, with the properties the body gives.
    /// </summary>
    /// <typeparam name="TContext">The database context whose entities the API exposes.</typeparam>
    /// <typeparam name="T">The entity type of the set.</typeparam>
    /// <param name="request">The request.</param>
    /// <param name="set">The set's descriptor.</param>
    /// <param name="edmSet">The set in the EDM model.</param>
    /// <param name="key">The key, as parsed.</param>
    /// <param name="expected">The concurrency token from <c>If-Match</c>, or <see langword="null"/> for no check.</param>
    /// <param name="replace">Whether the exposed properties the body leaves out are reset to their defaults.</param>
    /// <returns>A task that completes when the response is written.</returns>
    internal static async Task UpdateAsync<[DynamicallyAccessedMembers(Trimming.ContextMembers)] TContext, [DynamicallyAccessedMembers(Trimming.EntityMembers)] T>(
        ODataRequest<TContext> request,
        ODataEntitySet<T> set,
        IEdmEntitySet edmSet,
        KeySegment key,
        ConcurrencyToken? expected,
        bool replace)
        where TContext : DbContext
        where T : class
    {
        var http = request.Http;
        var schema = request.Schema;
        var clrKey = schema.KeyOf(set, key);
        var values = await ResourceReader.ReadValuesAsync(http, schema, set, edmSet, request.Options.MaxBodySize, update: true).ConfigureAwait(false);
        var changes = new List<(string Name, object? Value)>();
        foreach (var (property, value, isKey) in values)
        {
            if (isKey)
            {
                // A key in the body may repeat the URL's, as the body of a read does; it cannot change it.
                var part = key.Keys.FirstOrDefault(k => string.Equals(k.Key, property.Name, StringComparison.Ordinal));
                if (!KeyEquals(property.ClrValue(part.Value), value))
                {
                    throw ODataRequestException.BadRequest($"The key property '{property.Name}' in the body does not match the key in the URL.");
                }

                continue;
            }

            if (schema.IsConcurrencyToken(set, property.Name))
            {
                throw ODataRequestException.BadRequest(
                    $"The property '{property.Name}' is a concurrency token; send its ETag in If-Match instead.");
            }

            changes.Add((property.Name, value));
        }

        if (replace)
        {
            AddDefaults(schema, set, edmSet, key, changes);
        }

        var result = await request.Caller.UpdateAsync<T>(
            clrKey,
            c =>
            {
                foreach (var (name, value) in changes)
                {
                    c.Add([name], value);
                }
            },
            expected,
            http.RequestAborted).ConfigureAwait(false);
        if (result.Problem is { } problem)
        {
            await ODataErrors.WriteProblemAsync(http, problem).ConfigureAwait(false);
            return;
        }

        ODataHeaders.SetVersion(http.Response);
        var token = result.Value.Token;
        if (token is not null)
        {
            http.Response.Headers.ETag = ETags.Format(token);
        }

        if (new ODataHttpRequestMessage(http.Request).PreferHeader().ReturnContent != true)
        {
            http.Response.StatusCode = StatusCodes.Status204NoContent;
            return;
        }

        // The update has committed, so a read that fails or finds nothing is answered as an entity the caller can no
        // longer see: 204. A read that throws is logged rather than answered with 500, which would make a client retry
        // an update that took place.
        var uri = new ODataUri { ServiceRoot = request.Parser.ServiceRoot, Path = request.Path };
        ApiResult<Versioned<T>?> reread;
        try
        {
            reread = await ODataRows.FirstOrDefaultAsync(
                request.Caller.Query<T>().Where(ReadHandler.ByKey(schema, set, key)),
                schema.HasConcurrency(set),
                http.RequestAborted).ConfigureAwait(false);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            ODataLog.UpdateReadBackFailed(request.Logger, e, set.Name, uri.BuildUri(ODataUrlKeyDelimiter.Parentheses).AbsoluteUri);
            http.Response.StatusCode = StatusCodes.Status204NoContent;
            return;
        }

        if (reread.Value is not { } visible)
        {
            http.Response.StatusCode = StatusCodes.Status204NoContent;
            return;
        }

        http.Response.Headers[PreferenceAppliedHeader] = ReturnRepresentation;
        try
        {
            await ResourceWriter.WriteEntityAsync(http, schema, uri, edmSet, schema.ExposedProperties(set), visible).ConfigureAwait(false);
        }
        catch (Exception e) when (e is not OperationCanceledException && !http.Response.HasStarted)
        {
            // Same reasoning as the read-back: the update has committed, so a body that cannot be written is answered
            // as 204 with the new ETag, never 500.
            ODataLog.UpdateReadBackFailed(request.Logger, e, set.Name, uri.BuildUri(ODataUrlKeyDelimiter.Parentheses).AbsoluteUri);
            http.Response.Clear();
            ODataHeaders.SetVersion(http.Response);
            if (token is not null)
            {
                http.Response.Headers.ETag = ETags.Format(token);
            }

            http.Response.StatusCode = StatusCodes.Status204NoContent;
        }
    }

    /// <summary>
    /// Compares a key value in the body with the one in the URL; a binary key is compared byte by byte.
    /// </summary>
    /// <param name="url">The value in the URL, converted to the property's CLR type.</param>
    /// <param name="body">The value in the body, converted to the property's CLR type.</param>
    /// <returns>Whether the two values are equal.</returns>
    internal static bool KeyEquals(object? url, object? body) => StructuralComparisons.StructuralEqualityComparer.Equals(url, body);

    /// <summary>
    /// Adds, for a <c>PUT</c>, every exposed property the body left out that the core may change: <see langword="null"/>
    /// for one whose EDM type is nullable, <c>default</c> for a value type. Keys, generated properties, concurrency
    /// tokens and properties without a setter keep their values, as do those OData does not expose.
    /// </summary>
    private static void AddDefaults<T>(ODataSchema schema, ODataEntitySet<T> set, IEdmEntitySet edmSet, KeySegment key, List<(string Name, object? Value)> changes)
        where T : class
    {
        var given = changes.Select(c => c.Name).ToHashSet(StringComparer.Ordinal);
        foreach (var property in schema.ExposedProperties(set))
        {
            var name = property.Name;
            if (given.Contains(name)
                || !property.CanWrite
                || key.Keys.Any(k => string.Equals(k.Key, name, StringComparison.Ordinal))
                || schema.IsGenerated(set, name)
                || schema.IsConcurrencyToken(set, name))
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

    /// <summary>
    /// Updates at the set's entity type.
    /// </summary>
    private sealed class Updater<[DynamicallyAccessedMembers(Trimming.ContextMembers)] TContext>(
        ODataRequest<TContext> request,
        IEdmEntitySet edmSet,
        KeySegment key,
        ConcurrencyToken? expected,
        bool replace) : IODataSetVisitor
        where TContext : DbContext
    {
        public Task VisitAsync<[DynamicallyAccessedMembers(Trimming.EntityMembers)] T>(ODataEntitySet<T> set)
            where T : class
            => UpdateAsync(request, set, edmSet, key, expected, replace);
    }
}
