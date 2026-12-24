using System.ComponentModel;

namespace LittleMonkeyGene;

/// <summary>
/// A parameter of an operation: one member of its arguments record.
/// </summary>
/// <param name="Name">The parameter name.</param>
/// <param name="ClrType">The CLR type of one value (the element type for a collection).</param>
/// <param name="IsNullable">Whether the value may be missing or <see langword="null"/>.</param>
/// <param name="IsCollection">Whether the parameter is a collection of <paramref name="ClrType"/>.</param>
/// <param name="RecordType">The record type that describes the value, or <see langword="null"/> for a scalar.</param>
/// <remarks>
/// Nullability: <see cref="ParameterEntry.ClrType"/> is the underlying type, never <see cref="Nullable{T}"/>;
/// <see cref="ParameterEntry.IsNullable"/> is <see langword="true"/> for a <see cref="Nullable{T}"/> value type and for a
/// reference type annotated as nullable (<c>string?</c>). For a collection, <see cref="ParameterEntry.IsNullable"/> tells
/// whether the collection itself may be missing, and <see cref="ParameterEntry.ClrType"/> is its element type. The
/// nullability of a collection's elements is not described.
/// <para>For code the source generator writes; not a supported API, and it can change in any release. The generator ships with the library, so the code it writes always matches this version.</para>
/// </remarks>
[EditorBrowsable(EditorBrowsableState.Never)]
public sealed record ParameterEntry(string Name, Type ClrType, bool IsNullable, bool IsCollection, Type? RecordType);
