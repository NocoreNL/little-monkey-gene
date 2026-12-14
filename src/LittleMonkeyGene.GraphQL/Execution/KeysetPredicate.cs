using System.Linq.Expressions;

namespace LittleMonkeyGene;

/// <summary>
/// Builds the predicate that keeps the rows after a cursor: <c>(a &gt; x) || (a == x &amp;&amp; b &gt; y) || …</c>,
/// with <c>&lt;</c> for descending columns, from the descriptors' property reads and literals, so that it goes through
/// <see cref="ApiQuery{T}.Where"/> and the guard rewriter like any predicate.
/// </summary>
/// <remarks>
/// Comparisons take the shapes of <see cref="ValueComparison"/>, which Entity Framework Core turns into the same
/// comparisons <c>ORDER BY</c> uses. Null comes before every value ascending and after every value descending, on every
/// provider: <see cref="EntityProperty.Order{TRoot}"/>, along <see cref="EntitySet{T}.Identity"/>, orders through
/// Core's guarded ordering, which orders a nullable column first by its null rank (<c>e.Column == null ? 0 : 1</c>, in
/// the column's direction) and only then by the column, so providers that put null elsewhere by default (PostgreSQL,
/// Oracle) order the same way. The predicate compares that rank before the value, written as null tests so that they
/// stay plain column conditions (rank 0 is <c>e.Column == null</c>, rank 1 <c>e.Column != null</c>): after a null
/// ascending come every value (a higher rank) and the later nulls; after a null descending come only the later nulls;
/// after a value descending come the smaller values and every null (a lower rank). The cursor holds the column's
/// values; the rank is derived from them.
/// </remarks>
internal static class KeysetPredicate
{
    /// <summary>
    /// Builds the predicate.
    /// </summary>
    /// <typeparam name="T">The entity type.</typeparam>
    /// <param name="columns">
    /// The ordering's columns, in order; the list ends with the key properties, ascending, as Core appends them, so the
    /// ordering is total.
    /// </param>
    /// <param name="values">The cursor's values, one per column.</param>
    /// <returns>The predicate.</returns>
    /// <exception cref="ArgumentException">There are no columns, or not one value per column.</exception>
    /// <exception cref="GraphQLBadRequestException">A value does not fit its column.</exception>
    internal static Expression<Func<T, bool>> Build<T>(
        IReadOnlyList<(EntityProperty<T> Column, bool Descending)> columns,
        IReadOnlyList<object?> values)
        where T : class
    {
        ArgumentNullException.ThrowIfNull(columns);
        ArgumentNullException.ThrowIfNull(values);
        if (columns.Count == 0 || columns.Count != values.Count)
        {
            throw new ArgumentException("A keyset needs one value per column, and at least one column.", nameof(values));
        }

        var entity = Expression.Parameter(typeof(T), "e");
        Expression? later = null;
        for (var i = columns.Count - 1; i >= 0; i--)
        {
            var (column, descending) = columns[i];
            var access = column.Access(entity);
            var nullable = !access.Type.IsValueType || Nullable.GetUnderlyingType(access.Type) is not null;
            Expression? after;
            Expression equal;
            if (values[i] is null)
            {
                if (!nullable)
                {
                    throw new GraphQLBadRequestException(CursorCodec.Refusal);
                }

                var nothing = Expression.Constant(null, access.Type);
                after = descending ? null : Expression.NotEqual(access, nothing);
                equal = Expression.Equal(access, nothing);
            }
            else
            {
                var value = column.Literal(values[i]);
                after = ValueComparison.Make(descending ? ExpressionType.LessThan : ExpressionType.GreaterThan, access, value);
                if (descending && nullable)
                {
                    after = Expression.OrElse(after, Expression.Equal(access, Expression.Constant(null, access.Type)));
                }

                equal = Expression.Equal(access, value);
            }

            var tie = later is null ? null : Expression.AndAlso(equal, later);
            later = (after, tie) switch
            {
                (null, null) => Expression.Constant(false),
                (null, { }) => tie,
                ({ }, null) => after,
                _ => Expression.OrElse(after, tie),
            };
        }

        return Expression.Lambda<Func<T, bool>>(later!, entity);
    }
}
