using System.Collections.Concurrent;
using Microsoft.OpenApi;

namespace LittleMonkeyGene;

/// <summary>
/// The OpenAPI documents of one endpoint, one per version, each built on first use and then served as built. Each
/// <c>MapOData</c> endpoint has its own, so that its host hook is its own, even when several endpoints serve one
/// context. Nothing of a request is in a document: its server URL is <see cref="OpenApiDocuments.Server"/>.
/// </summary>
internal sealed class OpenApiDocumentCache
{
    private readonly ConcurrentDictionary<OpenApiSpecVersion, Lazy<Built>> _documents = new();
    private readonly Action<OpenApiDocument>? _configure;
    private readonly Action<Exception> _failed;
    private readonly Func<ODataSchema, OpenApiSpecVersion, OpenApiDocument> _convert;

    /// <summary>
    /// Initializes a new instance of the <see cref="OpenApiDocumentCache"/> class.
    /// </summary>
    /// <param name="configure">The endpoint's hook, run on each document before it is written, or <see langword="null"/>.</param>
    /// <param name="failed">Reports a failed build, once per failure, as it happens.</param>
    internal OpenApiDocumentCache(Action<OpenApiDocument>? configure, Action<Exception> failed)
        : this(configure, failed, OpenApiDocuments.Convert)
    {
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="OpenApiDocumentCache"/> class with its own conversion, for tests.
    /// </summary>
    /// <param name="configure">The endpoint's hook, run on each document before it is written, or <see langword="null"/>.</param>
    /// <param name="failed">Reports a failed build, once per failure, as it happens.</param>
    /// <param name="convert">Converts and repairs a schema's document, as <see cref="OpenApiDocuments.Convert"/> does.</param>
    internal OpenApiDocumentCache(
        Action<OpenApiDocument>? configure,
        Action<Exception> failed,
        Func<ODataSchema, OpenApiSpecVersion, OpenApiDocument> convert)
    {
        ArgumentNullException.ThrowIfNull(failed);
        ArgumentNullException.ThrowIfNull(convert);
        _configure = configure;
        _failed = failed;
        _convert = convert;
    }

    /// <summary>
    /// Gives the endpoint's OpenAPI document of a version as UTF-8 JSON.
    /// </summary>
    /// <param name="schema">The schema of the endpoint's context.</param>
    /// <param name="version">The OpenAPI version.</param>
    /// <returns>The document, or <see langword="null"/> when it cannot be built; the failure is already reported.</returns>
    /// <remarks>
    /// Concurrent first calls for a version build its document once and share it, or share its failure, which is
    /// reported once. The conversion and its repairs depend on the schema alone, so their failure is kept: no later
    /// call builds that version again or reports it again. A failure of the hook, or of writing what the hook left, is
    /// not kept: the next call builds the document again, and reports again if it fails again.
    /// </remarks>
    internal byte[]? Get(ODataSchema schema, OpenApiSpecVersion version)
    {
        ArgumentNullException.ThrowIfNull(schema);
        if (!_documents.TryGetValue(version, out var entry))
        {
            entry = _documents.GetOrAdd(
                version,
                static (v, state) => new Lazy<Built>(
                    () => state.Cache.Build(state.Schema, v),
                    LazyThreadSafetyMode.ExecutionAndPublication),
                (Cache: this, Schema: schema));
        }

        try
        {
            return entry.Value.Document;
        }
        catch
        {
            // Lazy keeps the exception, which Build has reported; the entry is dropped, unless another call already
            // replaced it, so the next call retries.
            _documents.TryRemove(new KeyValuePair<OpenApiSpecVersion, Lazy<Built>>(version, entry));
            return null;
        }
    }

    /// <summary>
    /// Builds a version's document: converts it, runs the hook and writes it. A conversion failure is reported and
    /// returned, so that it is kept; a later failure is reported and thrown, so that it is not.
    /// </summary>
    private Built Build(ODataSchema schema, OpenApiSpecVersion version)
    {
        OpenApiDocument document;
        try
        {
            document = _convert(schema, version);
        }
        catch (Exception e)
        {
            _failed(e);
            return new Built(null);
        }

        try
        {
            _configure?.Invoke(document);
            return new Built(OpenApiDocuments.Write(document, version));
        }
        catch (Exception e)
        {
            _failed(e);
            throw;
        }
    }

    /// <summary>
    /// A version's document, or <see langword="null"/> when its conversion failed.
    /// </summary>
    private sealed record Built(byte[]? Document);
}
