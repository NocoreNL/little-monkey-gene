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

    /// <summary>
    /// Builds <c>e =&gt; a1(e) || a2(e) || ...</c>: every alternative inlined onto one shared parameter and joined with
    /// <c>OrElse</c> as a balanced tree, level by level, so that the depth is the base-2 logarithm of the number of
    /// alternatives, rounded up, instead of the number itself. A deep tree would overflow the stack when EF visits it.
    /// </summary>
    /// <typeparam name="T">The entity type.</typeparam>
    /// <param name="alternatives">The predicates to join, such as one <see cref="For{T}"/> per key.</param>
    /// <returns>The predicate.</returns>
    /// <exception cref="ArgumentException">There are no alternatives.</exception>
    internal static Expression<Func<T, bool>> AnyOf<T>(IReadOnlyList<Expression<Func<T, bool>>> alternatives)
    {
        ArgumentNullException.ThrowIfNull(alternatives);
        if (alternatives.Count == 0)
        {
            throw new ArgumentException("There are no alternatives.", nameof(alternatives));
        }

        var entity = Expression.Parameter(typeof(T), "e");
        var level = alternatives.Select(alternative => ParameterReplacer.Inline(alternative, entity)).ToList();
        while (level.Count > 1)
        {
            var next = new List<Expression>((level.Count + 1) / 2);
            for (var i = 0; i < level.Count; i += 2)
            {
                next.Add(i + 1 < level.Count ? Expression.OrElse(level[i], level[i + 1]) : level[i]);
            }

            level = next;
        }

        return Expression.Lambda<Func<T, bool>>(level[0], entity);
    }

    // The body of () => value: the compiler captures the value in a closure, so the body reads a field of a constant,
    // which EF parameterises instead of inlining (Literals.Of does the same for a statically known type).
    private static MemberExpression Captured(object value)
    {
        Expression<Func<object>> holder = () => value;
        return (MemberExpression)holder.Body;
    }
}
