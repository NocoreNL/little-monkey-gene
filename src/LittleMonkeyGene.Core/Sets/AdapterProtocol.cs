namespace LittleMonkeyGene;

/// <summary>
/// What an adapter's protocol adds to Core's entity sets: how a value as the adapter's parser gives it becomes a value of
/// a property's CLR type, and the request exceptions the adapter answers a refusal with. Each adapter has one; the
/// descriptors <see cref="EntitySets"/> builds for it keep it.
/// </summary>
internal abstract class AdapterProtocol
{
    /// <summary>
    /// Converts a value to a CLR type, refusing a value that does not fit.
    /// </summary>
    /// <param name="value">The value, as the adapter's parser or reader gives it.</param>
    /// <param name="target">The CLR type to convert to; <see cref="Nullable{T}"/> accepts <see langword="null"/>.</param>
    /// <param name="result">The converted value, boxed; a boxed <c>T</c> for <c>T?</c>.</param>
    /// <returns>Whether the value fits <paramref name="target"/>.</returns>
    internal abstract bool TryConvert(object? value, Type target, out object? result);

    /// <summary>
    /// Makes the exception that refuses a value that does not fit its property.
    /// </summary>
    /// <param name="message">The message, which names the value, the property and its type.</param>
    /// <returns>The adapter's request exception, which Core never catches.</returns>
    internal abstract Exception BadValue(string message);

    /// <summary>
    /// Makes the exception that refuses <c>any</c> or <c>all</c> over a navigation to a single entity.
    /// </summary>
    /// <param name="navigation">The name of the navigation.</param>
    /// <returns>The adapter's request exception, which Core never catches.</returns>
    internal abstract Exception NotACollection(string navigation);
}
