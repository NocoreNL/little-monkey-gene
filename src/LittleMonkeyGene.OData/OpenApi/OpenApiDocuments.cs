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
    /// Builds the OpenAPI document of a schema as UTF-8 JSON.
    /// </summary>
    /// <param name="schema">The schema.</param>
    /// <param name="server">The document's server URL, relative: the path base, the endpoint's prefix and a slash.</param>
    /// <param name="version">The OpenAPI version to write.</param>
    /// <param name="configure">The host's hook, run on the document last, or <see langword="null"/>.</param>
    /// <returns>The document.</returns>
    /// <remarks>See <see cref="Convert"/>. An exception of the hook is not caught.</remarks>
    internal static byte[] Build(ODataSchema schema, string server, OpenApiSpecVersion version, Action<OpenApiDocument>? configure)
    {
        var document = Convert(schema, server, version, configure);
        using var text = new StringWriter(CultureInfo.InvariantCulture);
        document.SerializeAs(version, new OpenApiJsonWriter(text));
        return Encoding.UTF8.GetBytes(text.ToString());
    }

    /// <summary>
    /// Converts the EDM model of a schema to an OpenAPI document, repairs it and runs the host's hook on it.
    /// </summary>
    /// <param name="schema">The schema.</param>
    /// <param name="server">The document's server URL, relative: the path base, the endpoint's prefix and a slash.</param>
    /// <param name="version">The OpenAPI version the document will be written as.</param>
    /// <param name="configure">The host's hook, run on the document last, or <see langword="null"/>.</param>
    /// <returns>The document, as it will be written.</returns>
    /// <remarks>
    /// The server URL is relative, so that the document names no host. Collection responses describe <c>@odata.nextLink</c>, as the service pages them. The post-processing runs in
    /// this order: the schemas the converter shares between documents are copied; for 3.0, nullable references are
    /// repaired; properties the model marks read-only are marked <c>readOnly</c>; paths, methods and query options the
    /// service refuses are removed; then the hook runs, so that it sees, and may change, the document as served. An
    /// exception of the hook is not caught.
    /// </remarks>
    internal static OpenApiDocument Convert(ODataSchema schema, string server, OpenApiSpecVersion version, Action<OpenApiDocument>? configure)
    {
        ArgumentNullException.ThrowIfNull(schema);
        ArgumentException.ThrowIfNullOrEmpty(server);

        // The service root is relative, so that nothing of a request's host or scheme is in the document; the converter
        // only writes it, as the server URL and in the default description. A host's hook may set an absolute server.
        var settings = new OpenApiConvertSettings
        {
            EnableUnqualifiedCall = true,
            IncludeAssemblyInfo = false,
            EnableKeyAsSegment = false,
            ShowSchemaExamples = false,
            EnablePagination = true,
            ServiceRoot = new Uri(server, UriKind.Relative),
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
        configure?.Invoke(document);
        return document;
    }
}
