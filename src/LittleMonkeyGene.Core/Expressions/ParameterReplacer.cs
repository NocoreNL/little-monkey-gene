using System.Linq.Expressions;

namespace LittleMonkeyGene;

/// <summary>
/// Replaces one parameter of an expression with another expression, leaving everything else as it is.
/// </summary>
/// <param name="from">The parameter to replace.</param>
/// <param name="to">The expression that takes its place.</param>
internal sealed class ParameterReplacer(ParameterExpression from, Expression to) : ExpressionVisitor
{
    /// <summary>
    /// Gives the body of a one-parameter lambda with its parameter replaced.
    /// </summary>
    /// <param name="lambda">The lambda, such as a filter predicate.</param>
    /// <param name="replacement">The expression to put in place of the lambda's parameter.</param>
    /// <returns>The rewritten body.</returns>
    internal static Expression Inline(LambdaExpression lambda, Expression replacement)
        => new ParameterReplacer(lambda.Parameters[0], replacement).Visit(lambda.Body);

    /// <inheritdoc/>
    protected override Expression VisitParameter(ParameterExpression node)
        => node == from ? to : base.VisitParameter(node);
}
