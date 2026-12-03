using System.Linq.Expressions;

namespace LittleMonkeyGene;

/// <summary>
/// Re-expresses a predicate written against a base type or interface as a predicate over a concrete entity type.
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

    private sealed class ReplaceParameter(ParameterExpression from, Expression to) : ExpressionVisitor
    {
        protected override Expression VisitParameter(ParameterExpression node)
            => node == from ? to : base.VisitParameter(node);
    }
}
