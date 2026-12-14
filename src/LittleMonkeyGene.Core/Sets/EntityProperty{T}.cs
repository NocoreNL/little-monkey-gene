namespace LittleMonkeyGene;

/// <summary>
/// A scalar or owned-reference property of entity type <typeparamref name="T"/>, which reads and writes entities of
/// that type.
/// </summary>
/// <typeparam name="T">The type that declares the property.</typeparam>
internal abstract class EntityProperty<T> : EntityProperty
    where T : class
{
    private protected EntityProperty(string name)
        : base(name)
    {
    }

    /// <inheritdoc/>
    internal sealed override object? GetValue(object item) => Get((T)item);

    /// <summary>
    /// Reads the property's value from an entity.
    /// </summary>
    /// <param name="item">The entity.</param>
    /// <returns>The value, boxed.</returns>
    internal abstract object? Get(T item);

    /// <summary>
    /// Writes a value, converted to <see cref="EntityProperty.ValueType"/>, to an entity.
    /// </summary>
    /// <param name="item">The entity.</param>
    /// <param name="value">The value, as the adapter's parser or reader gives it.</param>
    /// <exception cref="InvalidOperationException">The property has no setter.</exception>
    /// <remarks>A value that does not fit throws the protocol's <see cref="AdapterProtocol.BadValue"/>.</remarks>
    internal abstract void Set(T item, object? value);
}
