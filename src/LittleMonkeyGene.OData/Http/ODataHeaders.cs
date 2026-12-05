using Microsoft.AspNetCore.Http;

namespace LittleMonkeyGene;

/// <summary>
/// Headers of responses the adapter writes itself rather than through an ODataLib message writer, which sets
/// them on its own.
/// </summary>
internal static class ODataHeaders
{
    /// <summary>
    /// The <c>Prefer</c> value that asks for no body in the response.
    /// </summary>
    internal const string ReturnMinimal = "return=minimal";

    /// <summary>
    /// The <c>Prefer</c> value that asks for the written entity in the response.
    /// </summary>
    internal const string ReturnRepresentation = "return=representation";

    private const string PreferenceAppliedHeader = "Preference-Applied";
    private const string VersionHeader = "OData-Version";
    private const string Version = "4.0";

    /// <summary>
    /// Marks a response as OData 4.0.
    /// </summary>
    /// <param name="response">The response.</param>
    internal static void SetVersion(HttpResponse response) => response.Headers[VersionHeader] = Version;

    /// <summary>
    /// Tells the client which of its <c>Prefer</c> values the response honours.
    /// </summary>
    /// <param name="response">The response.</param>
    /// <param name="preference">The preference applied, such as <see cref="ReturnMinimal"/>.</param>
    internal static void SetPreferenceApplied(HttpResponse response, string preference)
        => response.Headers[PreferenceAppliedHeader] = preference;
}
