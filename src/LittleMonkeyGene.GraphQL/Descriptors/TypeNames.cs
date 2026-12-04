namespace LittleMonkeyGene;

/// <summary>
/// Names CLR types in messages, so that <c>int?</c> reads as <c>Int32 (nullable)</c> rather than <c>Nullable`1</c>, and
/// <c>HashSet&lt;Book&gt;</c> as itself rather than <c>HashSet`1</c>.
/// </summary>
internal static class TypeNames
{
    /// <summary>
    /// Gives the name of a type for a message.
    /// </summary>
    /// <param name="type">The type.</param>
    /// <returns>The type's name, with nullable value types named after their underlying type.</returns>
    internal static string Of(Type type)
    {
        if (Nullable.GetUnderlyingType(type) is { } underlying)
        {
            return $"{Of(underlying)} (nullable)";
        }

        if (!type.IsGenericType)
        {
            return type.Name;
        }

        var name = type.Name;
        var tick = name.IndexOf('`', StringComparison.Ordinal);
        return $"{(tick < 0 ? name : name[..tick])}<{string.Join(", ", type.GetGenericArguments().Select(Of))}>";
    }
}
