using System.ComponentModel;

namespace LittleMonkeyGene;

/// <summary>
/// Thrown by <see cref="OperationEntry.CreateArgs"/> and <see cref="RecordEntry.CreateRecord"/> when a non-nullable
/// parameter or record member has no value, and by a generated factory when the record's constructor or an
/// initialized property throws an <see cref="ArgumentException"/>: the refusal a protocol adapter answers as a bad
/// argument, with its message, unlike any other exception of the table's factories, which is a bug in the table.
/// </summary>
/// <remarks>
/// For code the source generator writes; not a supported API, and it can change in any release. The generator
/// ships with the library, so the code it writes always matches this version.
/// </remarks>
[EditorBrowsable(EditorBrowsableState.Never)]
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

    /// <summary>
    /// Wraps a factory the generator writes so that an <see cref="ArgumentException"/> it throws, the validation of
    /// the record's constructor or of a property it initializes, becomes an <see cref="OperationArgumentException"/>
    /// with the same message and the original as its inner exception; an <see cref="OperationArgumentException"/>
    /// passes as it is, and any other exception is left alone. Hand-written tables do not call it, so for them only an
    /// <see cref="OperationArgumentException"/> is a bad argument.
    /// </summary>
    /// <typeparam name="T">The type the factory builds.</typeparam>
    /// <param name="create">The factory, building the record from its values by name.</param>
    /// <returns>The factory that converts the record's argument exceptions.</returns>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public static Func<IReadOnlyDictionary<string, object?>, T> Guard<T>(Func<IReadOnlyDictionary<string, object?>, T> create)
    {
        ArgumentNullException.ThrowIfNull(create);
        return values =>
        {
            try
            {
                return create(values);
            }
            catch (ArgumentException e) when (e is not OperationArgumentException)
            {
                throw new OperationArgumentException(e.Message, e);
            }
        };
    }
}
