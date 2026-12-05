namespace LittleMonkeyGene;

/// <summary>
/// Closes the value type of a <see cref="PropertyEntry{T}"/> without reflection.
/// </summary>
/// <typeparam name="T">The entity type.</typeparam>
/// <typeparam name="TResult">The result type.</typeparam>
internal interface IPropertyEntryVisitor<T, out TResult>
{
    /// <summary>
    /// Visits an entry with its value type closed.
    /// </summary>
    /// <typeparam name="TValue">The type of the property's value.</typeparam>
    /// <param name="entry">The entry.</param>
    /// <returns>The result.</returns>
    TResult Visit<TValue>(PropertyEntry<T, TValue> entry);
}
