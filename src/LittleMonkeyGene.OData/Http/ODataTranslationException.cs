namespace LittleMonkeyGene;

/// <summary>
/// A request the OData adapter cannot translate, such as a literal that does not fit the property it is compared
/// with. The message names the construct and is safe to return to the client as a <c>400</c>.
/// </summary>
internal sealed class ODataTranslationException : Exception
{
    /// <summary>
    /// Initializes a new instance of the <see cref="ODataTranslationException"/> class.
    /// </summary>
    /// <param name="message">The message, naming the construct that cannot be translated.</param>
    internal ODataTranslationException(string message)
        : base(message)
    {
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="ODataTranslationException"/> class.
    /// </summary>
    /// <param name="message">The message, naming the construct that cannot be translated.</param>
    /// <param name="innerException">The exception that caused this one.</param>
    internal ODataTranslationException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}
