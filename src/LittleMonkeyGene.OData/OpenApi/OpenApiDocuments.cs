using System.Globalization;
using System.Text;
using Microsoft.OpenApi;
using Microsoft.OpenApi.OData;

namespace LittleMonkeyGene;

/// <summary>
/// Builds the OpenAPI document of a schema with Microsoft's OData to OpenAPI converter, then repairs it
/// (<see cref="OpenApiPostProcessing"/>) and hands it to the host's hook.
/// </summary>
internal static class OpenApiDocuments
{
    /// <summary>
    /// The document's server URL, <c>./</c>: relative to the document's own URL, so that <c>/odata/$openapi</c> names
    /// <c>/odata/</c> behind any path base or forwarded prefix, and nothing of a request is in the document.
    /// </summary>
    internal const string Server = "./";

    /// <summary>
    /// Builds the OpenAPI document of a schema as UTF-8 JSON.
    /// </summary>
    /// <param name="schema">The schema.</param>
    /// <param name="version">The OpenAPI version to write.</param>
    /// <param name="configure">The host's hook, run on the document last, or <see langword="null"/>.</param>
    /// <returns>The document.</returns>
    /// <remarks>See <see cref="Convert"/>. An exception of the hook is not caught.</remarks>
    internal static byte[] Build(ODataSchema schema, OpenApiSpecVersion version, Action<OpenApiDocument>? configure)
    {
        var document = Convert(schema, version);
        configure?.Invoke(document);
        return Write(document, version);
    }

    /// <summary>
    /// Converts the EDM model of a schema to an OpenAPI document and repairs it; the host's hook is not run.
    /// </summary>
    /// <param name="schema">The schema.</param>
    /// <param name="version">The OpenAPI version the document will be written as.</param>
    /// <returns>A new document, the same for the same schema and version each time.</returns>
    /// <remarks>
    /// The server URL is <see cref="Server"/>. Collection responses describe <c>@odata.nextLink</c>, as the service
    /// pages them. The post-processing runs in this order: the schemas the converter shares between documents are
    /// copied; for 3.0, nullable references are repaired; properties the model marks read-only are marked
    /// <c>readOnly</c>; paths, methods and query options the service refuses are removed. The hook runs after this, so
    /// that it sees, and may change, the document as served.
    /// </remarks>
    internal static OpenApiDocument Convert(ODataSchema schema, OpenApiSpecVersion version)
    {
        ArgumentNullException.ThrowIfNull(schema);

        // The service root is relative to the document's URL, so that nothing of a request is in the document; the
        // converter only writes it, as the server URL and in the default description. A host's hook may set an
        // absolute server.
        var settings = new OpenApiConvertSettings
        {
            EnableUnqualifiedCall = true,
            IncludeAssemblyInfo = false,
            EnableKeyAsSegment = false,
            ShowSchemaExamples = false,
            EnablePagination = true,
            ServiceRoot = new Uri(Server, UriKind.Relative),
            OpenApiSpecVersion = version,
        };
        var document = schema.Model.ConvertToOpenApi(settings);
        OpenApiPostProcessing.DetachSharedSchemas(document);
        if (version == OpenApiSpecVersion.OpenApi3_0)
        {
            OpenApiPostProcessing.RepairNullableReferences(document);
        }

        OpenApiPostProcessing.MarkReadOnly(document, schema.Model);
        OpenApiPostProcessing.RemoveUnsupported(document, schema);
        return document;
    }

    /// <summary>
    /// Writes a document as UTF-8 JSON.
    /// </summary>
    /// <param name="document">The document.</param>
    /// <param name="version">The OpenAPI version to write.</param>
    /// <returns>The document's JSON.</returns>
    internal static byte[] Write(OpenApiDocument document, OpenApiSpecVersion version)
    {
        ArgumentNullException.ThrowIfNull(document);
        using var text = new StringWriter(CultureInfo.InvariantCulture);
        document.SerializeAs(version, new OpenApiJsonWriter(text));
        return Encoding.UTF8.GetBytes(text.ToString());
    }
}
