using System.ComponentModel;

namespace LittleMonkeyGene;

/// <summary>
/// A record type used by an operation, seen without its type.
/// </summary>
[EditorBrowsable(EditorBrowsableState.Never)]
public abstract class RecordEntry
{
    /// <summary>
    /// Initializes a new instance of the <see cref="RecordEntry"/> class.
    /// </summary>
    private protected RecordEntry()
    {
    }

    /// <summary>
    /// Gets the CLR type of the record.
    /// </summary>
    public abstract Type ClrType { get; }

    /// <summary>
    /// Gets the members of the record.
    /// </summary>
    public abstract IReadOnlyList<RecordMember> Members { get; }

    /// <summary>
    /// Builds the record from its values by member name, after checking that every non-nullable member has a value.
    /// </summary>
    /// <param name="values">The values by member name.</param>
    /// <param name="operationName">The name of the operation the record is an argument of, for the message.</param>
    /// <returns>The record.</returns>
    /// <exception cref="ArgumentException">A non-nullable member has no value.</exception>
    /// <exception cref="InvalidOperationException">The record is used only as a result and cannot be built.</exception>
    public abstract object CreateRecord(IReadOnlyDictionary<string, object?> values, string operationName);

    /// <summary>
    /// Checks that every non-nullable member has a value.
    /// </summary>
    /// <param name="values">The values by member name.</param>
    /// <param name="operationName">The name of the operation, for the message.</param>
    /// <exception cref="ArgumentException">A non-nullable member has no value.</exception>
    private protected void RequireMembers(IReadOnlyDictionary<string, object?> values, string operationName)
    {
        ArgumentNullException.ThrowIfNull(values);
        ArgumentException.ThrowIfNullOrEmpty(operationName);
        foreach (var member in Members)
        {
            if (!member.IsNullable && (!values.TryGetValue(member.Name, out var value) || value is null))
            {
                throw new ArgumentException($"The parameter {member.Name} of {operationName} is required.");
            }
        }
    }
}
