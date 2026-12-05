using System.Linq.Expressions;
using Microsoft.EntityFrameworkCore.Metadata;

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

    /// <summary>
    /// Builds <c>e =&gt; (K1)EF.Property&lt;object&gt;(e, "K1") == v1 &amp;&amp; ...</c> from the EF model: one
    /// equality per key part, joined with <c>AndAlso</c>, without generic instantiation at run time. Each value is
    /// read from a captured closure, so that EF sends it as a parameter and one cached query serves every key.
    /// </summary>
    /// <typeparam name="T">The entity type.</typeparam>
    /// <param name="key">The key properties, in key order.</param>
    /// <param name="values">The key values, one per key property and of its CLR type.</param>
    /// <returns>The predicate.</returns>
    /// <exception cref="ArgumentException">The key has no parts, or the values do not match it.</exception>
    internal static Expression<Func<T, bool>> For<T>(IReadOnlyList<IProperty> key, IReadOnlyList<object> values)
        where T : class
    {
        ArgumentNullException.ThrowIfNull(key);
        ArgumentNullException.ThrowIfNull(values);
        if (key.Count == 0)
        {
            throw new ArgumentException("The key has no properties.", nameof(key));
        }

        if (values.Count != key.Count)
        {
            throw new ArgumentException(
                $"The key has {key.Count} properties but {values.Count} values were given.",
                nameof(values));
        }

        var entity = Expression.Parameter(typeof(T), "e");
        Expression? body = null;
        for (var i = 0; i < key.Count; i++)
        {
            var property = key[i];
            var equal = Expression.Equal(
                Expression.Convert(EfProperty.Call(entity, property.Name), property.ClrType),
                Expression.Convert(Captured(values[i]), property.ClrType));
            body = body is null ? equal : Expression.AndAlso(body, equal);
        }

        return Expression.Lambda<Func<T, bool>>(body!, entity);
    }

    // The body of () => value: the compiler captures the value in a closure, so the body reads a field of a constant,
    // which EF parameterises instead of inlining (Literals.Of does the same for a statically known type).
    private static MemberExpression Captured(object value)
    {
        Expression<Func<object>> holder = () => value;
        return (MemberExpression)holder.Body;
    }
}
