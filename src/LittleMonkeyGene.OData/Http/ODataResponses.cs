using Microsoft.AspNetCore.Http;

namespace LittleMonkeyGene;

/// <summary>
/// Answers the adapter writes by hand, without an ODataLib message writer.
/// </summary>
internal static class ODataResponses
{
    /// <summary>
    /// Answers <c>204</c> with the OData version, and the given concurrency token as the <c>ETag</c> when there is one.
    /// Headers a caller set before stay.
    /// </summary>
    /// <param name="response">The response.</param>
    /// <param name="token">The concurrency token whose value is the new <c>ETag</c>, or <see langword="null"/> for none.</param>
    internal static void NoContent(HttpResponse response, ConcurrencyToken? token = null)
    {
        ArgumentNullException.ThrowIfNull(response);
        response.StatusCode = StatusCodes.Status204NoContent;
        ODataHeaders.SetVersion(response);
        if (token is not null)
        {
            response.Headers.ETag = ETags.Format(token);
        }
    }
}
