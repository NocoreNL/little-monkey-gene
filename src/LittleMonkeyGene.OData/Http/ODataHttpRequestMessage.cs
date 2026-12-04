using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Extensions;
using Microsoft.OData;

namespace LittleMonkeyGene;

/// <summary>
/// An OData request message over an ASP.NET Core request. Only the asynchronous stream is available, so a
/// synchronous read anywhere in the reader fails loudly instead of blocking a thread.
/// </summary>
/// <param name="request">The request.</param>
/// <param name="body">The stream to read the body from; <see langword="null"/> for the request's own.</param>
internal sealed class ODataHttpRequestMessage(HttpRequest request, Stream? body = null) : IODataRequestMessage
{
    /// <inheritdoc/>
    public IEnumerable<KeyValuePair<string, string>> Headers
        => request.Headers.Select(h => KeyValuePair.Create(h.Key, h.Value.ToString()));

    /// <inheritdoc/>
    public Uri Url
    {
        get => new(request.GetEncodedUrl());
        set => throw new NotSupportedException("The URL of an incoming request cannot be changed.");
    }

    /// <inheritdoc/>
    public string Method
    {
        get => request.Method;
        set => throw new NotSupportedException("The method of an incoming request cannot be changed.");
    }

    /// <inheritdoc/>
    public string GetHeader(string headerName)
        => request.Headers.TryGetValue(headerName, out var value) ? value.ToString() : null!;

    /// <inheritdoc/>
    public void SetHeader(string headerName, string headerValue)
        => throw new NotSupportedException("The headers of an incoming request cannot be changed.");

    /// <inheritdoc/>
    public Stream GetStream()
        => throw new NotSupportedException("The OData adapter reads requests asynchronously only.");

    /// <inheritdoc/>
    public Task<Stream> GetStreamAsync(CancellationToken cancellationToken) => Task.FromResult(body ?? request.Body);
}
