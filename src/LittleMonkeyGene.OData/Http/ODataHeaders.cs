using Microsoft.AspNetCore.Http;

namespace LittleMonkeyGene;

/// <summary>
/// Headers of responses the adapter writes itself rather than through an ODataLib message writer, which sets
/// them on its own.
/// </summary>
internal static class ODataHeaders
{
    private const string VersionHeader = "OData-Version";
    private const string Version = "4.0";

    /// <summary>
    /// Marks a response as OData 4.0.
    /// </summary>
    /// <param name="response">The response.</param>
    internal static void SetVersion(HttpResponse response) => response.Headers[VersionHeader] = Version;
}
