namespace LittleMonkeyGene;

/// <summary>
/// A request body in a format the OData adapter does not read: anything but OData JSON. It is answered with
/// <c>415 Unsupported Media Type</c>; the message is safe to return to the client.
/// </summary>
internal sealed class UnsupportedBodyException : Exception
{
    /// <summary>
    /// Initializes a new instance of the <see cref="UnsupportedBodyException"/> class.
    /// </summary>
    /// <param name="message">The message, which is safe to return to the client.</param>
    internal UnsupportedBodyException(string message)
        : base(message)
    {
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="UnsupportedBodyException"/> class.
    /// </summary>
    /// <param name="message">The message, which is safe to return to the client.</param>
    /// <param name="innerException">The exception that caused this one.</param>
    internal UnsupportedBodyException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}
