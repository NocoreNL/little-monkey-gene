using System.Linq.Expressions;
using Microsoft.EntityFrameworkCore;

namespace LittleMonkeyGene;

/// <summary>
/// Finds a call that the query of a composable function or of an <see cref="IQuerySource{T}"/> must not make,
/// anywhere in it: <c>Include</c> or <c>ThenInclude</c>, which would read related entities past their filters, or
/// <c>IgnoreQueryFilters</c>, which would drop the host's query filters.
/// </summary>
internal sealed class RefusedCallFinder : ExpressionVisitor
{
    private string? _found;

    /// <summary>
    /// Finds the first refused call in a query.
    /// </summary>
    /// <param name="expression">The query's expression.</param>
    /// <returns>
    /// <c>Include</c> for <c>Include</c> or <c>ThenInclude</c>, <c>IgnoreQueryFilters</c>, or
    /// <see langword="null"/> when the query makes no refused call.
    /// </returns>
    internal static string? Find(Expression expression)
    {
        var finder = new RefusedCallFinder();
        finder.Visit(expression);
        return finder._found;
    }

    /// <inheritdoc/>
    protected override Expression VisitMethodCall(MethodCallExpression node)
    {
        var refused = node.Method.DeclaringType != typeof(EntityFrameworkQueryableExtensions)
            ? null
            : node.Method.Name switch
            {
                nameof(EntityFrameworkQueryableExtensions.Include)
                    or nameof(EntityFrameworkQueryableExtensions.ThenInclude) => nameof(EntityFrameworkQueryableExtensions.Include),
                nameof(EntityFrameworkQueryableExtensions.IgnoreQueryFilters) => nameof(EntityFrameworkQueryableExtensions.IgnoreQueryFilters),
                _ => null,
            };
        if (refused is not null)
        {
            _found ??= refused;
            return node;
        }

        return base.VisitMethodCall(node);
    }
}
