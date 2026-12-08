using System.Collections.Concurrent;
using Microsoft.OpenApi;

namespace LittleMonkeyGene;

/// <summary>
/// The OpenAPI documents of one endpoint, one per version, each built on first use and then served as built. Each
/// <c>MapOData</c> endpoint has its own, so that its server URL and its host hook are its own, even when several
/// endpoints serve one context.
/// </summary>
internal sealed class OpenApiDocumentCache
{
    private readonly ConcurrentDictionary<OpenApiSpecVersion, Lazy<byte[]>> _documents = new();
    private readonly Action<OpenApiDocument>? _configure;

    /// <summary>
    /// Initializes a new instance of the <see cref="OpenApiDocumentCache"/> class.
    /// </summary>
    /// <param name="configure">The endpoint's hook, run on each document before it is written, or <see langword="null"/>.</param>
    internal OpenApiDocumentCache(Action<OpenApiDocument>? configure) => _configure = configure;

    /// <summary>
    /// Gives the endpoint's OpenAPI document of a version as UTF-8 JSON.
    /// </summary>
    /// <param name="schema">The schema of the endpoint's context.</param>
    /// <param name="version">The OpenAPI version.</param>
    /// <param name="server">
    /// The document's server URL, relative: the request's path base, the endpoint's configured prefix and a slash.
    /// Only the call that builds a version's document uses it. It holds nothing of the request's host or scheme, so no
    /// client can change it; the path base is the host's own configuration, so taking it from the first request that
    /// builds a version is safe.
    /// </param>
    /// <returns>The document.</returns>
    /// <remarks>
    /// Concurrent first calls for a version build its document once and share it. When the build throws, the hook
    /// included, the exception reaches every call that waited for that build, and nothing is kept: the next call
    /// builds it again.
    /// </remarks>
    internal byte[] Get(ODataSchema schema, OpenApiSpecVersion version, string server)
    {
        ArgumentNullException.ThrowIfNull(schema);
        ArgumentException.ThrowIfNullOrEmpty(server);
        if (!_documents.TryGetValue(version, out var entry))
        {
            entry = _documents.GetOrAdd(
                version,
                static (v, build) => new Lazy<byte[]>(
                    () => OpenApiDocuments.Build(build.Schema, build.Server, v, build.Configure),
                    LazyThreadSafetyMode.ExecutionAndPublication),
                (Schema: schema, Server: server, Configure: _configure));
        }

        try
        {
            return entry.Value;
        }
        catch
        {
            // Lazy keeps the exception; the entry is dropped, unless another call already replaced it, so the next
            // call retries.
            _documents.TryRemove(new KeyValuePair<OpenApiSpecVersion, Lazy<byte[]>>(version, entry));
            throw;
        }
    }
}
