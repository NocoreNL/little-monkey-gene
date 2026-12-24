using System.ComponentModel;

namespace LittleMonkeyGene;

/// <summary>
/// A record type used by an operation, seen without its type.
/// </summary>
/// <remarks>
/// For code the source generator writes; not a supported API, and it can change in any release. The generator
/// ships with the library, so the code it writes always matches this version.
/// </remarks>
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
    /// <exception cref="OperationArgumentException">A non-nullable member has no value, or the record of a generated table refuses one with an <see cref="ArgumentException"/>.</exception>
    /// <exception cref="InvalidOperationException">The record is used only as a result and cannot be built.</exception>
    public abstract object CreateRecord(IReadOnlyDictionary<string, object?> values, string operationName);

    /// <summary>
    /// Reads one member of a record through its getter, for an adapter that writes a result record without knowing its
    /// type.
    /// </summary>
    /// <param name="record">The record, of <see cref="ClrType"/>.</param>
    /// <param name="member">The index of the member in <see cref="Members"/>.</param>
    /// <returns>The member's value.</returns>
    internal abstract object? Read(object record, int member);

    /// <summary>
    /// Checks that every non-nullable member has a value.
    /// </summary>
    /// <param name="values">The values by member name.</param>
    /// <param name="operationName">The name of the operation, for the message.</param>
    /// <exception cref="OperationArgumentException">A non-nullable member has no value.</exception>
    private protected void RequireMembers(IReadOnlyDictionary<string, object?> values, string operationName)
    {
        ArgumentNullException.ThrowIfNull(values);
        ArgumentException.ThrowIfNullOrEmpty(operationName);
        foreach (var member in Members)
        {
            if (!member.IsNullable && (!values.TryGetValue(member.Name, out var value) || value is null))
            {
                throw new OperationArgumentException($"The parameter {member.Name} of {operationName} is required.");
            }
        }
    }
}
