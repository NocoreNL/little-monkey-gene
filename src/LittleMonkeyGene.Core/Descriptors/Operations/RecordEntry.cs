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
}
