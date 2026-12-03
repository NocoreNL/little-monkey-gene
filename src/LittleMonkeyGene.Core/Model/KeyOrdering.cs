using System.Linq.Expressions;
using System.Reflection;
using Microsoft.EntityFrameworkCore;

namespace LittleMonkeyGene;

/// <summary>
/// Orders a query by the key of its entity type, whose CLR type the core does not know: each key property is read
/// as <c>EF.Property&lt;object&gt;(e, name)</c>, which needs no generic instantiation at run time.
/// </summary>
internal static class KeyOrdering
{
    // EF.Property<object>, closed by the compiler in a C# expression template.
    private static readonly MethodInfo PropertyMethod = ((MethodCallExpression)PropertyTemplate.Body).Method;

    private static Expression<Func<object, object>> PropertyTemplate => e => EF.Property<object>(e, string.Empty);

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
        return Expression.Lambda<Func<T, object>>(
            Expression.Call(PropertyMethod, entity, Expression.Constant(name)),
            entity);
    }
}
