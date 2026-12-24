using System.ComponentModel;

namespace LittleMonkeyGene;

/// <summary>
/// A record type used by an operation, as an argument (built through <see cref="Create"/>) or as a result (read
/// through the getters of its members).
/// </summary>
/// <typeparam name="TRecord">The record type.</typeparam>
/// <remarks>
/// For code the source generator writes; not a supported API, and it can change in any release. The generator
/// ships with the library, so the code it writes always matches this version.
/// </remarks>
[EditorBrowsable(EditorBrowsableState.Never)]
public sealed class RecordEntry<TRecord> : RecordEntry
{
    /// <summary>
    /// Initializes a new instance of the <see cref="RecordEntry{TRecord}"/> class.
    /// </summary>
    /// <param name="members">The members of the record.</param>
    /// <param name="create">Builds the record from its values by member name, or <see langword="null"/> for a result-only record.</param>
    public RecordEntry(IReadOnlyList<RecordMember<TRecord>> members, Func<IReadOnlyDictionary<string, object?>, TRecord>? create)
    {
        ArgumentNullException.ThrowIfNull(members);
        TypedMembers = members;
        Create = create;
    }

    /// <inheritdoc/>
    public override Type ClrType => typeof(TRecord);

    /// <inheritdoc/>
    public override IReadOnlyList<RecordMember> Members => TypedMembers;

    /// <summary>
    /// Gets the members of the record with their getters.
    /// </summary>
    public IReadOnlyList<RecordMember<TRecord>> TypedMembers { get; }

    /// <summary>
    /// Gets the factory building the record from its values by member name, or <see langword="null"/> for a
    /// result-only record.
    /// </summary>
    public Func<IReadOnlyDictionary<string, object?>, TRecord>? Create { get; }

    /// <inheritdoc/>
    public override object CreateRecord(IReadOnlyDictionary<string, object?> values, string operationName)
    {
        var create = Create ?? throw new InvalidOperationException($"The record {typeof(TRecord).Name} is a result only and cannot be built.");
        RequireMembers(values, operationName);
        return create(values)!;
    }

    /// <inheritdoc/>
    internal override object? Read(object record, int member) => TypedMembers[member].Get((TRecord)record);
}
