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
[EditorBrowsable(EditorBrowsableState.Never)]
public sealed record ParameterEntry(string Name, Type ClrType, bool IsNullable, bool IsCollection, Type? RecordType);
