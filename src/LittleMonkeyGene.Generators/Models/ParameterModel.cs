namespace LittleMonkeyGene.Generators;

/// <summary>
/// A parameter of an operation, or a member of a record type: one property of the record.
/// </summary>
/// <param name="Name">The property name.</param>
/// <param name="ClrType">The fully qualified underlying type of one value: without <c>Nullable</c>, the element type for a collection.</param>
/// <param name="IsNullable">Whether the value may be missing: a <c>Nullable</c> value type or an annotated reference type.</param>
/// <param name="IsCollection">Whether the property is a collection of <paramref name="ClrType"/>.</param>
/// <param name="RecordType">The record type that describes one value, or <see langword="null"/> for a scalar.</param>
/// <param name="DeclaredType">The fully qualified declared type, with its nullable annotation.</param>
/// <param name="ElementType">The fully qualified declared element type of a collection, or <see langword="null"/>.</param>
/// <param name="InConstructor">Whether the record's constructor takes the value; otherwise an object initializer sets it.</param>
internal sealed record ParameterModel(
    string Name,
    string ClrType,
    bool IsNullable,
    bool IsCollection,
    string? RecordType,
    string DeclaredType,
    string? ElementType,
    bool InConstructor);
