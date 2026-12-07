using System.ComponentModel;

namespace LittleMonkeyGene;

/// <summary>
/// A member of a record type used by an operation, seen without its record type.
/// </summary>
/// <param name="Name">The member name.</param>
/// <param name="ClrType">The CLR type of one value (the element type for a collection).</param>
/// <param name="IsNullable">Whether the value may be missing or <see langword="null"/>.</param>
/// <param name="IsCollection">Whether the member is a collection of <paramref name="ClrType"/>.</param>
/// <param name="RecordType">The record type that describes the value, or <see langword="null"/> for a scalar.</param>
[EditorBrowsable(EditorBrowsableState.Never)]
public record RecordMember(string Name, Type ClrType, bool IsNullable, bool IsCollection, Type? RecordType);
