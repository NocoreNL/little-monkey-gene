using System.Linq.Expressions;

namespace LittleMonkeyGene;

/// <summary>
/// Builds the predicate that picks the entity with a key.
/// </summary>
internal static class KeyPredicate
{
    /// <summary>
    /// Builds <c>e =&gt; e.K1 == v1 &amp;&amp; e.K2 == v2 ...</c>: one equality per key part, joined with
    /// <c>AndAlso</c>, each value through <see cref="IPropertyDescriptor.Literal"/> so that it becomes a parameter.
    /// </summary>
    /// <typeparam name="T">The entity type.</typeparam>
    /// <param name="key">The key properties, with their values as the adapter's parser gives them.</param>
    /// <returns>The predicate.</returns>
    /// <exception cref="ArgumentException">The key has no parts.</exception>
    internal static Expression<Func<T, bool>> Of<T>(IReadOnlyList<(IPropertyDescriptor Property, object? Value)> key)
    {
        ArgumentNullException.ThrowIfNull(key);
        if (key.Count == 0)
        {
            throw new ArgumentException("The key has no properties.", nameof(key));
        }

        var entity = Expression.Parameter(typeof(T), "e");
        Expression? body = null;
        foreach (var (property, value) in key)
        {
            var equal = Expression.Equal(property.Access(entity), property.Literal(value));
            body = body is null ? equal : Expression.AndAlso(body, equal);
        }

        return Expression.Lambda<Func<T, bool>>(body!, entity);
    }
}
