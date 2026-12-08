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
    /// <param name="serviceRoot">The service root, the document's server URL.</param>
    /// <param name="version">The OpenAPI version to write.</param>
    /// <param name="configure">The host's hook, run on the document last, or <see langword="null"/>.</param>
    /// <returns>The document.</returns>
    /// <remarks>
    /// The post-processing runs in this order: the schemas the converter shares between documents are copied; for 3.0, nullable references are repaired; properties the model marks
    /// read-only are marked <c>readOnly</c>; paths, methods and query options the service refuses are removed; then
    /// the hook runs, so that it sees, and may change, the document as served. An exception of the hook is not caught.
    /// </remarks>
    internal static byte[] Build(ODataSchema schema, Uri serviceRoot, OpenApiSpecVersion version, Action<OpenApiDocument>? configure)
    {
        ArgumentNullException.ThrowIfNull(schema);
        ArgumentNullException.ThrowIfNull(serviceRoot);
        var settings = new OpenApiConvertSettings
        {
            EnableUnqualifiedCall = true,
            IncludeAssemblyInfo = false,
            EnableKeyAsSegment = false,
            ShowSchemaExamples = false,
            ServiceRoot = serviceRoot,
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
        using var text = new StringWriter(CultureInfo.InvariantCulture);
        document.SerializeAs(version, new OpenApiJsonWriter(text));
        return Encoding.UTF8.GetBytes(text.ToString());
    }
}
