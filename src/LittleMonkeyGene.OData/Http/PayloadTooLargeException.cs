namespace LittleMonkeyGene;

/// <summary>
/// A request body larger than <see cref="ODataOptions.MaxBodySize"/>. It is answered with
/// <c>413 Payload Too Large</c>; the message is safe to return to the client.
/// </summary>
internal sealed class PayloadTooLargeException : Exception
{
    /// <summary>
    /// Initializes a new instance of the <see cref="PayloadTooLargeException"/> class.
    /// </summary>
    /// <param name="limit">The largest body accepted, in bytes.</param>
    internal PayloadTooLargeException(long limit)
        : base($"The request body is larger than {limit} bytes.")
    {
    }
}
