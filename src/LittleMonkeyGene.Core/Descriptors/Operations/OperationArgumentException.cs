namespace LittleMonkeyGene;

/// <summary>
/// Thrown by <see cref="OperationEntry.CreateArgs"/> and <see cref="RecordEntry.CreateRecord"/> when a non-nullable
/// parameter or record member has no value: the refusal a protocol adapter answers as a bad argument, unlike any other
/// exception of the table's factories, which is a bug in the table.
/// </summary>
public sealed class OperationArgumentException : ArgumentException
{
    /// <summary>
    /// Initializes a new instance of the <see cref="OperationArgumentException"/> class.
    /// </summary>
    public OperationArgumentException()
    {
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="OperationArgumentException"/> class with a message.
    /// </summary>
    /// <param name="message">The message, naming the parameter and the operation.</param>
    public OperationArgumentException(string? message)
        : base(message)
    {
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="OperationArgumentException"/> class with a message and the
    /// exception that caused it.
    /// </summary>
    /// <param name="message">The message, naming the parameter and the operation.</param>
    /// <param name="innerException">The exception that caused this one.</param>
    public OperationArgumentException(string? message, Exception? innerException)
        : base(message, innerException)
    {
    }
}
