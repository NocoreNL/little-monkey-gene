using Microsoft.AspNetCore.Http;
using Microsoft.OData;

namespace LittleMonkeyGene;

/// <summary>
/// An OData response message over an ASP.NET Core response. Only the asynchronous stream is available, so a
/// synchronous write anywhere in the writer fails loudly instead of blocking a thread.
/// </summary>
/// <param name="response">The response.</param>
internal sealed class ODataHttpResponseMessage(HttpResponse response) : IODataResponseMessage
{
    /// <inheritdoc/>
    public IEnumerable<KeyValuePair<string, string>> Headers
        => response.Headers.Select(h => KeyValuePair.Create(h.Key, h.Value.ToString()));

    /// <inheritdoc/>
    public int StatusCode
    {
        get => response.StatusCode;
        set => response.StatusCode = value;
    }

    /// <inheritdoc/>
    public string GetHeader(string headerName)
        => response.Headers.TryGetValue(headerName, out var value) ? value.ToString() : null!;

    /// <inheritdoc/>
    public void SetHeader(string headerName, string headerValue)
    {
        if (headerValue is null)
        {
            response.Headers.Remove(headerName);
        }
        else
        {
            response.Headers[headerName] = headerValue;
        }
    }

    /// <inheritdoc/>
    public Stream GetStream()
        => throw new NotSupportedException("The OData adapter writes responses asynchronously only.");

    /// <inheritdoc/>
    public Task<Stream> GetStreamAsync(CancellationToken cancellationToken) => Task.FromResult(response.Body);
}
