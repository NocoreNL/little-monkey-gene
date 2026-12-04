namespace LittleMonkeyGene;

/// <summary>
/// Names CLR types in messages, so that <c>int?</c> reads as <c>Int32 (nullable)</c> rather than <c>Nullable`1</c>.
/// </summary>
internal static class TypeNames
{
    /// <summary>
    /// Gives the name of a type for a message.
    /// </summary>
    /// <param name="type">The type.</param>
    /// <returns>The type's name, with nullable value types named after their underlying type.</returns>
    internal static string Of(Type type)
        => Nullable.GetUnderlyingType(type) is { } underlying ? $"{underlying.Name} (nullable)" : type.Name;
}
