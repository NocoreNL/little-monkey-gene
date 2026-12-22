using Microsoft.OData.UriParser;

namespace LittleMonkeyGene;

/// <summary>
/// Measures how deeply a bound <c>$filter</c> is nested, in levels of operator nesting, for the top-level filter, which
/// the request parser checks once ODataLib has bound it, and for the nested filters of an expansion, which reach the
/// translator already bound; redundant parentheses vanish in the bound expression and do not count.
/// </summary>
internal static class FilterDepth
{
    /// <summary>
    /// Measures a filter's nesting in the levels <see cref="ODataOptions.MaxFilterDepth"/> counts: each operator,
    /// function call, <c>not</c>, <c>any</c> and <c>all</c> inside another is a level, so that each <c>not</c> of a
    /// chain counts one, and a filter without any nesting, such as <c>Quantity gt 1</c>, has none.
    /// </summary>
    /// <remarks>
    /// A chain of operators of one precedence written without parentheses, <c>a and b and c</c>,
    /// <c>a add b sub c</c> or <c>a gt b eq c</c>, binds to the left and is as deep as <c>a and b</c>, as it is in the
    /// text.
    /// </remarks>
    /// <param name="filter">The bound filter expression.</param>
    /// <returns>The number of levels.</returns>
    internal static int Of(SingleValueNode filter)
    {
        ArgumentNullException.ThrowIfNull(filter);
        return Math.Max(0, Levels(filter, continuesChain: false) - 1);
    }

    private static QueryNode Unwrap(QueryNode node)
    {
        while (node is ConvertNode conversion)
        {
            node = conversion.Source;
        }

        return node;
    }

    /// <summary>
    /// Groups the operators the way the top-level parser chains them: operators of one group bind to the left in one
    /// loop. ODataLib 9's <c>UriQueryExpressionParser</c> has a loop each for <c>mul</c>/<c>div</c>/<c>mod</c>,
    /// <c>add</c>/<c>sub</c>, the comparisons (<c>eq</c>, <c>ne</c>, <c>gt</c>, <c>ge</c>, <c>lt</c> and <c>le</c>
    /// together, in <c>ParseComparison</c>), <c>and</c>, <c>or</c>, and <c>has</c>.
    /// </summary>
    private static int Precedence(BinaryOperatorKind kind) => kind switch
    {
        BinaryOperatorKind.Multiply or BinaryOperatorKind.Divide or BinaryOperatorKind.Modulo => 1,
        BinaryOperatorKind.Add or BinaryOperatorKind.Subtract => 2,
        BinaryOperatorKind.Equal or BinaryOperatorKind.NotEqual
            or BinaryOperatorKind.GreaterThan or BinaryOperatorKind.GreaterThanOrEqual
            or BinaryOperatorKind.LessThan or BinaryOperatorKind.LessThanOrEqual => 3,
        BinaryOperatorKind.And => 4,
        BinaryOperatorKind.Or => 5,
        _ => 100 + (int)kind,
    };

    private static int Levels(QueryNode node, bool continuesChain)
    {
        switch (node)
        {
            case BinaryOperatorNode binary:
                var left = Unwrap(binary.Left);
                var chained = left is BinaryOperatorNode other && Precedence(other.OperatorKind) == Precedence(binary.OperatorKind);
                return (continuesChain ? 0 : 1) + Math.Max(Levels(left, chained), Levels(binary.Right, continuesChain: false));
            case UnaryOperatorNode unary:
                return 1 + Levels(unary.Operand, continuesChain: false);
            case ConvertNode conversion:
                return Levels(conversion.Source, continuesChain: false);
            case SingleValueFunctionCallNode function:
                return 1 + function.Parameters.Select(p => Levels(p, continuesChain: false)).DefaultIfEmpty(0).Max();
            case LambdaNode lambda:
                return 1 + (lambda.Body is { } body ? Levels(body, continuesChain: false) : 0);
            default:
                return 0;
        }
    }
}
