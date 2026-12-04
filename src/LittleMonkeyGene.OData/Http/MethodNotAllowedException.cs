namespace LittleMonkeyGene;

/// <summary>
/// A request whose method the addressed resource does not support, such as <c>POST</c> to an entity by key. It is
/// answered with <c>405 Method Not Allowed</c> and an <c>Allow</c> header; the message is safe to return to the client.
/// </summary>
internal sealed class MethodNotAllowedException : Exception
{
    /// <summary>
    /// Initializes a new instance of the <see cref="MethodNotAllowedException"/> class.
    /// </summary>
    /// <param name="allow">The methods the resource supports, as the <c>Allow</c> header lists them.</param>
    /// <param name="message">The message, which is safe to return to the client.</param>
    internal MethodNotAllowedException(string allow, string message)
        : base(message)
    {
        Allow = allow;
    }

    /// <summary>
    /// Gets the methods the resource supports, as the <c>Allow</c> header lists them.
    /// </summary>
    internal string Allow { get; }
}
