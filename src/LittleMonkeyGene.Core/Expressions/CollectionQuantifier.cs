using System.Linq.Expressions;
using System.Reflection;

namespace LittleMonkeyGene;

/// <summary>
/// Builds <c>Enumerable.Any</c> and <c>Enumerable.All</c> over a collection of <typeparamref name="TChild"/>. The methods
/// come from compiler-written expression templates, never from a lookup by name.
/// </summary>
/// <typeparam name="TChild">The element type.</typeparam>
internal static class CollectionQuantifier<TChild>
{
    // Enumerable.Any<TChild> and Enumerable.All<TChild>, closed by the compiler in C# expression templates.
    private static readonly MethodInfo AnyMethod = ((MethodCallExpression)AnyTemplate.Body).Method;
    private static readonly MethodInfo AnyPredicateMethod = ((MethodCallExpression)AnyPredicateTemplate.Body).Method;
    private static readonly MethodInfo AllMethod = ((MethodCallExpression)AllTemplate.Body).Method;

    private static Expression<Func<IEnumerable<TChild>, bool>> AnyTemplate => source => source.Any();

    private static Expression<Func<IEnumerable<TChild>, bool>> AnyPredicateTemplate => source => source.Any(element => true);

    private static Expression<Func<IEnumerable<TChild>, bool>> AllTemplate => source => source.All(element => true);

    /// <summary>
    /// Builds <c>source.Any()</c>, or <c>source.Any(element =&gt; body)</c> when there is a body.
    /// </summary>
    /// <param name="source">The collection, an <see cref="IEnumerable{T}"/> of <typeparamref name="TChild"/>.</param>
    /// <param name="body">Builds the predicate from the element, or <see langword="null"/> for "has any".</param>
    /// <returns>The call.</returns>
    internal static Expression Any(Expression source, Func<ParameterExpression, Expression>? body)
    {
        ArgumentNullException.ThrowIfNull(source);
        return body is null
            ? Expression.Call(AnyMethod, source)
            : Expression.Call(AnyPredicateMethod, source, Predicate(body));
    }

    /// <summary>
    /// Builds <c>source.All(element =&gt; body)</c>.
    /// </summary>
    /// <param name="source">The collection, an <see cref="IEnumerable{T}"/> of <typeparamref name="TChild"/>.</param>
    /// <param name="body">Builds the predicate from the element.</param>
    /// <returns>The call.</returns>
    internal static Expression All(Expression source, Func<ParameterExpression, Expression> body)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(body);
        return Expression.Call(AllMethod, source, Predicate(body));
    }

    private static Expression<Func<TChild, bool>> Predicate(Func<ParameterExpression, Expression> body)
    {
        // A new parameter for every lambda: the guard rewriter refuses a parameter bound by two lambdas.
        var element = Expression.Parameter(typeof(TChild), "element");
        return Expression.Lambda<Func<TChild, bool>>(body(element), element);
    }
}
