using System.Diagnostics.CodeAnalysis;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.OData;
using Microsoft.OData.Edm;
using Microsoft.OData.UriParser;

namespace LittleMonkeyGene;

/// <summary>
/// Answers a write that has committed with the entity, read back by key through the API, so that the response holds
/// only what the caller may see. Since the write took place, the answer never becomes a failure: a read that finds
/// nothing, that fails or whose entity cannot be written is answered with the write's status without a body, and a
/// failure is logged rather than answered with <c>500</c>, which would make a client retry the write.
/// </summary>
internal static class ReadBack
{
    private const string PreferenceAppliedHeader = "Preference-Applied";

    /// <summary>
    /// Reads the entity with a key back and writes it, or falls back to a response without a body.
    /// </summary>
    /// <typeparam name="TContext">The database context whose entities the API exposes.</typeparam>
    /// <typeparam name="T">The entity type of the set.</typeparam>
    /// <param name="request">The request, whose response carries the write's headers and has not started.</param>
    /// <param name="set">The set's descriptor.</param>
    /// <param name="edmSet">The set in the EDM model.</param>
    /// <param name="key">The entity's key.</param>
    /// <param name="uri">The URI the context URL is made from.</param>
    /// <param name="answer">The statuses, headers and log of the response.</param>
    /// <returns>A task that completes when the response is written.</returns>
    internal static async Task WriteAsync<[DynamicallyAccessedMembers(Trimming.ContextMembers)] TContext, [DynamicallyAccessedMembers(Trimming.EntityMembers)] T>(
        ODataRequest<TContext> request,
        ODataEntitySet<T> set,
        IEdmEntitySet edmSet,
        KeySegment key,
        ODataUri uri,
        Answer answer)
        where TContext : DbContext
        where T : class
    {
        var http = request.Http;
        var schema = request.Schema;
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
            answer.Failed(e);
            http.Response.StatusCode = answer.Fallback;
            return;
        }

        if (reread.Value is not { } visible)
        {
            http.Response.StatusCode = answer.Fallback;
            return;
        }

        if (answer.PreferenceApplied is { } preference)
        {
            http.Response.Headers[PreferenceAppliedHeader] = preference;
        }

        try
        {
            await ResourceWriter.WriteEntityAsync(http, schema, uri, edmSet, schema.ExposedProperties(set), visible, answer.Status).ConfigureAwait(false);
        }
        catch (Exception e) when (e is not OperationCanceledException && !http.Response.HasStarted)
        {
            answer.Failed(e);
            http.Response.Clear();
            answer.Headers(http.Response);
            http.Response.StatusCode = answer.Fallback;
        }
    }

    /// <summary>
    /// How a read-back is answered.
    /// </summary>
    /// <param name="Status">The status of a response with the entity.</param>
    /// <param name="Fallback">The status of a response without a body.</param>
    /// <param name="Headers">Sets the write's headers again, on a response cleared after a failed write of the entity.</param>
    /// <param name="Failed">Logs a failure to read the entity back or to write it.</param>
    /// <param name="PreferenceApplied">The <c>Preference-Applied</c> header of a response with the entity, if any.</param>
    internal sealed record Answer(int Status, int Fallback, Action<HttpResponse> Headers, Action<Exception> Failed, string? PreferenceApplied = null);
}
