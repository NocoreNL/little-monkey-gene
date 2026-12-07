using System.Text;
using System.Xml;
using System.Xml.Linq;
using Microsoft.AspNetCore.Http;
using Microsoft.OData;
using Microsoft.OData.Edm;
using Microsoft.OData.Edm.Csdl;

namespace LittleMonkeyGene;

/// <summary>
/// Writes the service document and the metadata document with the asynchronous writer.
/// </summary>
internal static class ODataDocuments
{
    private const string DefaultNamespaceTerm = "Org.OData.Core.V1.DefaultNamespace";

    private static readonly XNamespace Edm = "http://docs.oasis-open.org/odata/ns/edm";

    /// <summary>
    /// Writes the service document, which lists every entity set but the nested-only ones, as OData JSON.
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
            // GenerateServiceDocument lists every entity set; a nested-only one is marked as not included, and left out.
            var document = schema.Model.GenerateServiceDocument();
            var container = schema.Model.EntityContainer;
            document.EntitySets = [.. document.EntitySets.Where(s => container.FindEntitySet(s.Name) is not { IncludeInServiceDocument: false })];
            await writer.WriteServiceDocumentAsync(document).ConfigureAwait(false);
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
        var metadata = schema.Metadata;
        ODataHeaders.SetVersion(http.Response);
        http.Response.ContentType = "application/xml";
        http.Response.ContentLength = metadata.Length;
        await http.Response.Body.WriteAsync(metadata, http.RequestAborted).ConfigureAwait(false);
    }

    /// <summary>
    /// Writes the metadata document of a model as UTF-8 CSDL XML, with its namespace annotated as
    /// <c>Core.DefaultNamespace</c>, so that clients may call its operations by their unqualified names (OData 4.01).
    /// The EDM library has no annotation target for a schema, so the annotation is added to the written document.
    /// </summary>
    /// <param name="model">The EDM model.</param>
    /// <returns>The document.</returns>
    /// <exception cref="InvalidOperationException">The EDM library cannot write the model.</exception>
    internal static byte[] Csdl(IEdmModel model)
    {
        ArgumentNullException.ThrowIfNull(model);
        var document = new XDocument();
        using (var writer = document.CreateWriter())
        {
            if (!CsdlWriter.TryWriteCsdl(model, writer, out var errors))
            {
                throw new InvalidOperationException($"The EDM model cannot be written as CSDL: {string.Join("; ", errors)}");
            }
        }

        var schemaNamespace = model.EntityContainer.Namespace;
        document.Descendants(Edm + "Schema")
            .Single(s => string.Equals((string?)s.Attribute("Namespace"), schemaNamespace, StringComparison.Ordinal))
            .AddFirst(new XElement(Edm + "Annotation", new XAttribute("Term", DefaultNamespaceTerm), new XAttribute("Bool", "true")));

        using var stream = new MemoryStream();
        using (var writer = XmlWriter.Create(stream, new XmlWriterSettings { Encoding = new UTF8Encoding(false) }))
        {
            document.Save(writer);
        }

        return stream.ToArray();
    }

    private static ODataMessageWriterSettings Settings(ODataFormat format)
    {
        var settings = new ODataMessageWriterSettings { EnableMessageStreamDisposal = false, Version = ODataVersion.V4 };
        settings.SetContentType(format);
        return settings;
    }
}
