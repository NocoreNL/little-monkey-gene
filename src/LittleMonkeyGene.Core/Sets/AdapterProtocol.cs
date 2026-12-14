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
    /// <remarks>
    /// The descriptors cast <paramref name="result"/> to <paramref name="target"/> without checking it, so on success an
    /// implementation keeps this contract: it gives <see langword="null"/> only for a target that accepts it (a
    /// reference type or a <see cref="Nullable{T}"/>), and any other result has exactly the target type, <c>T</c> for a
    /// target <c>T?</c> (an instance of the target for a reference type); never a value of a type that merely converts
    /// to it, such as a <see cref="long"/> for an <see cref="int"/>, which would not unbox.
    /// </remarks>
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
