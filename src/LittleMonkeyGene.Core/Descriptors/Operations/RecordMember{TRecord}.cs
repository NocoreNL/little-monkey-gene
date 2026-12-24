using System.ComponentModel;

namespace LittleMonkeyGene;

/// <summary>
/// A member of a record type used by an operation. It serves argument records, which are built through the record's
/// factory, and result records, which are read through <paramref name="Get"/>.
/// </summary>
/// <typeparam name="TRecord">The record type.</typeparam>
/// <param name="Name">The member name.</param>
/// <param name="ClrType">The CLR type of one value (the element type for a collection).</param>
/// <param name="IsNullable">Whether the value may be missing or <see langword="null"/>.</param>
/// <param name="IsCollection">Whether the member is a collection of <paramref name="ClrType"/>.</param>
/// <param name="RecordType">The record type that describes the value, or <see langword="null"/> for a scalar.</param>
/// <param name="Get">Reads the member from a record.</param>
/// <remarks>
/// For code the source generator writes; not a supported API, and it can change in any release. The generator
/// ships with the library, so the code it writes always matches this version.
/// </remarks>
[EditorBrowsable(EditorBrowsableState.Never)]
public sealed record RecordMember<TRecord>(
    string Name,
    Type ClrType,
    bool IsNullable,
    bool IsCollection,
    Type? RecordType,
    Func<TRecord, object?> Get)
    : RecordMember(Name, ClrType, IsNullable, IsCollection, RecordType);
