namespace LittleMonkeyGene;

/// <summary>
/// Packs the parts of a key as the core takes a key: one value, or an <see cref="object"/> array in key order for a
/// composite key, each part of its key property's type.
/// </summary>
internal static class EntityKeys
{
    /// <summary>
    /// Packs the parts of a key, each converted to its key property's type with <see cref="EntityProperty.ClrValue"/>.
    /// </summary>
    /// <param name="parts">The key properties with their values, in primary-key order.</param>
    /// <param name="setName">The name of the entity set the key is of, which a refusal names.</param>
    /// <returns>The value of a single key, or an array of the parts of a composite key, in the order given.</returns>
    /// <exception cref="InvalidOperationException">A part has no value.</exception>
    /// <remarks>A value that does not fit its key property throws the protocol's <see cref="AdapterProtocol.BadValue"/>.</remarks>
    internal static object Pack(IReadOnlyList<(EntityProperty Property, object? Value)> parts, string setName)
    {
        ArgumentNullException.ThrowIfNull(parts);
        ArgumentException.ThrowIfNullOrEmpty(setName);
        var values = new object[parts.Count];
        for (var i = 0; i < values.Length; i++)
        {
            var (property, value) = parts[i];
            ArgumentNullException.ThrowIfNull(property, nameof(parts));

            // Checked before the conversion, which would refuse null as a value that does not fit.
            values[i] = (value is null ? null : property.ClrValue(value))
                ?? throw new InvalidOperationException($"The key of '{setName}' has no value for '{property.Name}'.");
        }

        return values.Length == 1 ? values[0] : values;
    }
}
