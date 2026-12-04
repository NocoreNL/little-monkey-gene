using System.Linq.Expressions;
using System.Reflection;

namespace LittleMonkeyGene;

/// <summary>
/// Builds the ordering comparisons (<c>&gt;</c>, <c>&gt;=</c>, <c>&lt;</c>, <c>&lt;=</c>) of <c>where</c> and of keyset
/// predicates in shapes Entity Framework Core translates to the column's own SQL comparison, so that they agree with
/// <c>ORDER BY</c>: strings through <see cref="string.Compare(string, string)"/>, enums through their underlying values,
/// <see cref="Guid"/> through <c>CompareTo</c>, <see cref="bool"/> (false before true) through <c>&amp;&amp;</c> and
/// <c>!</c>, every other type through its operator. The methods come from compiler-written templates, never from a
/// lookup by name.
/// </summary>
internal static class ValueComparison
{
    // Enum ordering compares the underlying values; these are the underlying types an enum can have.
    private static readonly Dictionary<Type, Type> NullableUnderlying = new()
    {
        [typeof(byte)] = typeof(byte?),
        [typeof(sbyte)] = typeof(sbyte?),
        [typeof(short)] = typeof(short?),
        [typeof(ushort)] = typeof(ushort?),
        [typeof(int)] = typeof(int?),
        [typeof(uint)] = typeof(uint?),
        [typeof(long)] = typeof(long?),
        [typeof(ulong)] = typeof(ulong?),
    };

    /// <summary>
    /// Gets <see cref="string.Compare(string, string)"/>, closed by the compiler.
    /// </summary>
    private static MethodInfo StringCompare { get; } = CompareMethod((string? a, string? b) => string.Compare(a, b) > 0);

    // The compiler's 0 from a template: the shape Entity Framework Core turns into a comparison of the operands.
    private static Expression Zero { get; } = ((BinaryExpression)((Expression<Func<string, string, bool>>)((a, b) => string.Compare(a, b) > 0)).Body).Right;

    private static MethodInfo GuidCompareTo { get; } = CompareMethod((Guid a, Guid b) => a.CompareTo(b) > 0);

    /// <summary>
    /// Compares two operands of one type.
    /// </summary>
    /// <param name="type">
    /// <see cref="ExpressionType.GreaterThan"/>, <see cref="ExpressionType.GreaterThanOrEqual"/>,
    /// <see cref="ExpressionType.LessThan"/> or <see cref="ExpressionType.LessThanOrEqual"/>.
    /// </param>
    /// <param name="left">The left operand, typically a property read.</param>
    /// <param name="right">The right operand, of the same type.</param>
    /// <returns>The comparison.</returns>
    /// <exception cref="InvalidOperationException">The type has no ordering.</exception>
    internal static Expression Make(ExpressionType type, Expression left, Expression right)
    {
        if (left.Type == typeof(string))
        {
            // string has no ordering operators: string.Compare(a, b) > 0, which EF translates to a > b.
            return Expression.MakeBinary(type, Expression.Call(StringCompare, left, right), Zero);
        }

        var underlying = Nullable.GetUnderlyingType(left.Type) ?? left.Type;
        if (underlying.IsEnum)
        {
            // Enums have no ordering operators either; their underlying values are ordered as the members are declared.
            var number = Enum.GetUnderlyingType(underlying);
            var target = underlying == left.Type ? number : NullableUnderlying[number];
            return Expression.MakeBinary(type, Expression.Convert(left, target), Expression.Convert(right, target));
        }

        if (underlying == typeof(Guid))
        {
            // No operators either: a.CompareTo(b) > 0, which EF translates to a > b. Only for values, never null.
            return Expression.MakeBinary(type, Expression.Call(As(left, underlying), GuidCompareTo, As(right, underlying)), Zero);
        }

        if (underlying == typeof(bool))
        {
            // false before true: a > b is a && !b, a >= b is a || !b, and the other way round. Only for values.
            var (a, b) = (As(left, underlying), As(right, underlying));
            return type switch
            {
                ExpressionType.GreaterThan => Expression.AndAlso(a, Expression.Not(b)),
                ExpressionType.GreaterThanOrEqual => Expression.OrElse(a, Expression.Not(b)),
                ExpressionType.LessThan => Expression.AndAlso(Expression.Not(a), b),
                ExpressionType.LessThanOrEqual => Expression.OrElse(Expression.Not(a), b),
                _ => throw new InvalidOperationException($"{type} is not an ordering comparison."),
            };
        }

        return Expression.MakeBinary(type, left, right);
    }

    private static Expression As(Expression operand, Type type) => operand.Type == type ? operand : Expression.Convert(operand, type);

    private static MethodInfo CompareMethod<TValue>(Expression<Func<TValue, TValue, bool>> template)
        => ((MethodCallExpression)((BinaryExpression)template.Body).Left).Method;
}
