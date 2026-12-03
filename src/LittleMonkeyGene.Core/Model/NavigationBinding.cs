using System.Linq.Expressions;

namespace LittleMonkeyGene;

/// <summary>
/// The non-generic face of a navigation between two entity types.
/// </summary>
internal abstract class NavigationBinding
{
    internal abstract string Name { get; }

    internal abstract Type ParentType { get; }

    internal abstract Type ChildType { get; }

    internal abstract bool IsCollection { get; }

    internal abstract IQueryable Navigate(IQueryable parents);

    /// <summary>
    /// Restricts a collection reached through this navigation to the elements a filter accepts.
    /// </summary>
    /// <param name="collection">An expression of the collection, typed as a sequence of the child type.</param>
    /// <param name="filter">A predicate over the child type.</param>
    /// <returns><c>Enumerable.Where(collection, filter)</c>.</returns>
    internal abstract Expression FilterCollection(Expression collection, LambdaExpression filter);
}
