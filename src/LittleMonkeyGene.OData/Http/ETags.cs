using Microsoft.AspNetCore.Http;
using Microsoft.Net.Http.Headers;

namespace LittleMonkeyGene;

/// <summary>
/// Turns concurrency tokens into ETags and reads the token a write expects from its <c>If-Match</c> header. The only
/// tags issued are weak, <c>W/"token"</c>; <c>If-Match</c> accepts one tag, weak or strong, or <c>*</c>. Accepting a
/// weak tag departs from the strong comparison RFC 9110 asks of <c>If-Match</c>; it is OData practice. <c>*</c> asks only
/// that the row exist (see <see cref="IfMatch.Answer"/>).
/// </summary>
internal static class ETags
{
    /// <summary>
    /// Gives the ETag of a concurrency token.
    /// </summary>
    /// <param name="token">The token.</param>
    /// <returns>The weak entity tag <c>W/"token"</c>.</returns>
    internal static string Format(ConcurrencyToken token)
    {
        ArgumentNullException.ThrowIfNull(token);
        return $"W/\"{token}\"";
    }

    /// <summary>
    /// Reads the precondition a write's <c>If-Match</c> header sets.
    /// </summary>
    /// <param name="request">The request.</param>
    /// <param name="schema">The schema of the set.</param>
    /// <param name="set">The entity set written to.</param>
    /// <returns>
    /// The expected token, whose <see cref="IfMatch.Token"/> is <see langword="null"/> when <c>If-Match</c> is left out
    /// or is <c>*</c>; <see cref="IfMatch.AnyVersion"/> tells <c>*</c> apart.
    /// </returns>
    /// <exception cref="ODataRequestException">
    /// <c>If-None-Match</c> is given, or <c>If-Match</c> holds several tags, a tag this service did not issue, or a tag
    /// for a set without concurrency tokens.
    /// </exception>
    internal static IfMatch Expected(HttpRequest request, ODataSchema schema, ODataEntitySet set)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(schema);
        ArgumentNullException.ThrowIfNull(set);
        if (request.Headers.ContainsKey(HeaderNames.IfNoneMatch))
        {
            throw ODataRequestException.BadRequest("If-None-Match is not supported.");
        }

        var header = request.Headers.IfMatch;
        if (string.IsNullOrWhiteSpace(header.ToString()))
        {
            return default;
        }

        if (!EntityTagHeaderValue.TryParseStrictList(header, out var tags) || tags.Count == 0)
        {
            throw Malformed();
        }

        if (tags.Count > 1)
        {
            throw ODataRequestException.BadRequest("The If-Match header must hold one ETag or *.");
        }

        var tag = tags[0];
        if (tag.Equals(EntityTagHeaderValue.Any))
        {
            return new IfMatch(null, AnyVersion: true);
        }

        if (!schema.HasConcurrency(set))
        {
            throw ODataRequestException.BadRequest($"The entity set '{set.Name}' has no ETags; If-Match must be * or left out.");
        }

        // The tag's value includes its quotes.
        var quoted = tag.Tag.AsSpan();
        return ConcurrencyToken.TryParse(quoted[1..^1].ToString(), out var token) ? new IfMatch(token, AnyVersion: false) : throw Malformed();
    }

    private static ODataRequestException Malformed()
        => ODataRequestException.BadRequest("The If-Match header is not an ETag this service issued.");
}
