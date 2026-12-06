using System.Linq.Expressions;

namespace LittleMonkeyGene;

/// <summary>
/// An ordering key whose collections are filtered, together with the visibility of the references it reads.
/// An ordering step orders first by <see cref="Rank"/>, when there is one, so that rows with a hidden reference sort
/// last; then by <see cref="NullRank"/>, when there is one, so that null sorts first ascending and last descending on
/// every provider; and then by <see cref="KeyBody"/>, in which a hidden value is replaced by the default, so that it
/// never decides a position. Callers never assemble the condition themselves.
/// </summary>
/// <param name="Body">
/// The key's body, with every collection navigation restricted to its visible elements and without a top-level
/// conversion, so it may be of a narrower type than the key.
/// </param>
/// <param name="Visible">
/// The conjunction of the guards of every reference the key reads outside nested lambdas, each true when the
/// reference is missing or visible; <see langword="null"/> when the key reads no reference that has filters.
/// </param>
/// <param name="ReadsReferences">
/// Whether the key reads a reference navigation outside nested lambdas, with or without filters. The database reads
/// a missing reference's columns as null, so such a key can be null even when its type cannot hold null.
/// </param>
internal readonly record struct GuardedKey(Expression Body, Expression? Visible, bool ReadsReferences)
{
    /// <summary>
    /// Gets the body of the visibility key, <c>Visible ? 0 : 1</c> of type <see cref="int"/>, which an ordering step
    /// orders by before the key itself; <see langword="null"/> when no reference can be hidden.
    /// </summary>
    internal Expression? Rank
        => Visible is null ? null : Expression.Condition(Visible, Expression.Constant(0), Expression.Constant(1));

    /// <summary>
    /// Gets the body of the null key, <c>value == null ? 0 : 1</c> of type <see cref="int"/> over the guarded value,
    /// which an ordering step orders by in the key's own direction after <see cref="Rank"/> and before the key itself:
    /// null first ascending and last descending, on every provider, as SQLite, SQL Server and OData have it, where
    /// PostgreSQL alone would sort null last ascending. <see langword="null"/> when the value cannot be null: a value
    /// type other than <see cref="Nullable{T}"/>, read without a reference. A value type read through a reference is
    /// compared boxed, which the database reads as the value's own null test.
    /// </summary>
    internal Expression? NullRank
    {
        get
        {
            var value = Guarded;
            if (value.Type.IsValueType && Nullable.GetUnderlyingType(value.Type) is null)
            {
                if (!ReadsReferences)
                {
                    return null;
                }

                value = Expression.Convert(value, typeof(object));
            }

            return Expression.Condition(
                Expression.Equal(value, Expression.Constant(null, value.Type)),
                Expression.Constant(0),
                Expression.Constant(1));
        }
    }

    /// <summary>
    /// Gets the guarded value, <c>Visible ? Body : default</c>, of the body's own type.
    /// </summary>
    private Expression Guarded => Visible is null ? Body : Expression.Condition(Visible, Body, Expression.Default(Body.Type));

    /// <summary>
    /// Builds the body of the guarded key, of the key's declared type: <c>Visible ? Body : default</c>, converted to
    /// <paramref name="keyType"/> around the whole condition when the body is narrower. A conversion inside the
    /// condition does not translate.
    /// </summary>
    /// <param name="keyType">The declared type of the key, <c>TKey</c> of the caller's lambda.</param>
    /// <returns>An expression of type <paramref name="keyType"/> over the key's parameters.</returns>
    internal Expression KeyBody(Type keyType)
    {
        ArgumentNullException.ThrowIfNull(keyType);
        var value = Guarded;
        return value.Type == keyType ? value : Expression.Convert(value, keyType);
    }
}
