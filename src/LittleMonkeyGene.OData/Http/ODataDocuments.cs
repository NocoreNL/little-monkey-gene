using Microsoft.AspNetCore.Http;
using Microsoft.OData;

namespace LittleMonkeyGene;

/// <summary>
/// Writes the service document and the metadata document with the asynchronous writer.
/// </summary>
internal static class ODataDocuments
{
    /// <summary>
    /// Writes the service document, which lists every entity set, as OData JSON.
    /// </summary>
    /// <param name="http">The request.</param>
    /// <param name="schema">The EDM model.</param>
    /// <param name="serviceRoot">The service root, ending in a slash.</param>
    /// <returns>A task that completes when the document is written.</returns>
    internal static async Task WriteServiceDocumentAsync(HttpContext http, ODataSchema schema, Uri serviceRoot)
    {
        var settings = Settings(ODataFormat.Json);
        settings.BaseUri = serviceRoot;
        settings.ODataUri = new ODataUri { ServiceRoot = serviceRoot };
        var writer = new ODataMessageWriter(new ODataHttpResponseMessage(http.Response), settings, schema.Model);
        await using (writer.ConfigureAwait(false))
        {
            await writer.WriteServiceDocumentAsync(schema.Model.GenerateServiceDocument()).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Writes the metadata document as CSDL XML.
    /// </summary>
    /// <param name="http">The request.</param>
    /// <param name="schema">The EDM model.</param>
    /// <returns>A task that completes when the document is written.</returns>
    internal static async Task WriteMetadataAsync(HttpContext http, ODataSchema schema)
    {
        var writer = new ODataMessageWriter(new ODataHttpResponseMessage(http.Response), Settings(ODataFormat.Metadata), schema.Model);
        await using (writer.ConfigureAwait(false))
        {
            await writer.WriteMetadataDocumentAsync().ConfigureAwait(false);
        }
    }

    private static ODataMessageWriterSettings Settings(ODataFormat format)
    {
        var settings = new ODataMessageWriterSettings { EnableMessageStreamDisposal = false, Version = ODataVersion.V4 };
        settings.SetContentType(format);
        return settings;
    }
}
