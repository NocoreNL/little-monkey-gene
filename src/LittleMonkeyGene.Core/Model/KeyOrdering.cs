using System.Linq.Expressions;

namespace LittleMonkeyGene;

/// <summary>
/// Orders a query by the key of its entity type, whose CLR type the core does not know: each key property is
/// read with <see cref="EfProperty"/>, which needs no generic instantiation at run time.
/// </summary>
internal static class KeyOrdering
{
    /// <summary>
    /// Orders a query ascending by the given key properties, in the order given.
    /// </summary>
    /// <typeparam name="T">The entity type.</typeparam>
    /// <param name="source">The query.</param>
    /// <param name="keyNames">The names of the key properties; at least one.</param>
    /// <returns>The ordered query.</returns>
    internal static IOrderedQueryable<T> OrderByKey<T>(IQueryable<T> source, IReadOnlyList<string> keyNames)
        where T : class
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(keyNames);
        if (keyNames.Count == 0)
        {
            throw new ArgumentException("At least one key name is needed.", nameof(keyNames));
        }

        return ThenBy(source.OrderBy(Property<T>(keyNames[0])), keyNames.Skip(1));
    }

    /// <summary>
    /// Adds the given key properties, ascending and in the order given, to an ordered query.
    /// </summary>
    /// <typeparam name="T">The entity type.</typeparam>
    /// <param name="source">The query, already ordered.</param>
    /// <param name="keyNames">The names of the key properties.</param>
    /// <returns>The ordered query.</returns>
    internal static IOrderedQueryable<T> ThenByKey<T>(IOrderedQueryable<T> source, IReadOnlyList<string> keyNames)
        where T : class
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(keyNames);
        return ThenBy(source, keyNames);
    }

    /// <summary>
    /// Orders a query again by an ordering taken from below it, such as the ordering a composable function returned
    /// under its root filters: each call is repeated with its own method and key on top of the query.
    /// </summary>
    /// <typeparam name="T">The entity type.</typeparam>
    /// <param name="source">The query.</param>
    /// <param name="ordering">The <c>OrderBy</c> call first, then each <c>ThenBy</c> call, all over <typeparamref name="T"/>.</param>
    /// <returns>The ordered query.</returns>
    internal static IOrderedQueryable<T> Repeat<T>(IQueryable<T> source, IReadOnlyList<MethodCallExpression> ordering)
        where T : class
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(ordering);
        if (ordering.Count == 0)
        {
            throw new ArgumentException("At least one ordering call is needed.", nameof(ordering));
        }

        var expression = source.Expression;
        foreach (var call in ordering)
        {
            // The closed method of the original call: no generic method is made here.
            expression = Expression.Call(null, call.Method, expression, call.Arguments[1]);
        }

        return (IOrderedQueryable<T>)source.Provider.CreateQuery<T>(expression);
    }

    private static IOrderedQueryable<T> ThenBy<T>(IOrderedQueryable<T> source, IEnumerable<string> keyNames)
        where T : class
    {
        foreach (var name in keyNames)
        {
            source = source.ThenBy(Property<T>(name));
        }

        return source;
    }

    private static Expression<Func<T, object>> Property<T>(string name)
        where T : class
    {
        var entity = Expression.Parameter(typeof(T), "e");
        return Expression.Lambda<Func<T, object>>(EfProperty.Call(entity, name), entity);
    }
}
