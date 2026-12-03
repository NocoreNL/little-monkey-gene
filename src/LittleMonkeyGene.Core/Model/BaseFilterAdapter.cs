using System.Linq.Expressions;

namespace LittleMonkeyGene;

/// <summary>
/// Re-expresses predicates written against a related type as predicates over a concrete entity type.
/// </summary>
internal static class BaseFilterAdapter
{
    internal static Expression<Func<T, bool>> Adapt<T, TBase>(Expression<Func<TBase, bool>> predicate)
        where T : class
        where TBase : class
    {
        var parameter = Expression.Parameter(typeof(T), predicate.Parameters[0].Name);
        var replacement = Expression.Convert(parameter, typeof(TBase));
        var body = new ReplaceParameter(predicate.Parameters[0], replacement).Visit(predicate.Body);
        return Expression.Lambda<Func<T, bool>>(body, parameter);
    }

    /// <summary>
    /// Re-expresses a predicate over a derived type as a predicate over a base entity type: rows of the derived
    /// type must satisfy it, rows of other types pass.
    /// </summary>
    internal static Expression<Func<T, bool>> AdaptDerived<T, TDerived>(Expression<Func<TDerived, bool>> predicate)
        where T : class
        where TDerived : class, T
    {
        var parameter = Expression.Parameter(typeof(T), predicate.Parameters[0].Name);
        var replacement = Expression.Convert(parameter, typeof(TDerived));
        var body = new ReplaceParameter(predicate.Parameters[0], replacement).Visit(predicate.Body);
        return Expression.Lambda<Func<T, bool>>(
            Expression.OrElse(Expression.Not(Expression.TypeIs(parameter, typeof(TDerived))), body),
            parameter);
    }

    private sealed class ReplaceParameter(ParameterExpression from, Expression to) : ExpressionVisitor
    {
        protected override Expression VisitParameter(ParameterExpression node)
            => node == from ? to : base.VisitParameter(node);
    }
}
