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

    /// <summary>
    /// Follows the navigation from a query of parents: every child of a collection, or the related entity of a
    /// reference, kept once per parent. A missing reference yields nothing, never <see langword="null"/>.
    /// </summary>
    /// <param name="parents">A query of the parent type.</param>
    /// <returns>A query of the child type.</returns>
    internal abstract IQueryable Navigate(IQueryable parents);

    /// <summary>
    /// Restricts a collection reached through this navigation to the elements a filter accepts.
    /// </summary>
    /// <param name="collection">An expression of the collection, typed as a sequence of the child type.</param>
    /// <param name="filter">A predicate over the child type.</param>
    /// <returns><c>Enumerable.Where(collection, filter)</c>.</returns>
    internal abstract Expression FilterCollection(Expression collection, LambdaExpression filter);

    /// <summary>
    /// Reads the navigation on a parent: the registered template's body with its parameter replaced.
    /// </summary>
    /// <param name="parent">An expression of the parent type.</param>
    /// <returns>The navigation read on <paramref name="parent"/>, typed as the template's body.</returns>
    internal abstract Expression Access(Expression parent);

    /// <summary>
    /// Projects a collection reached through this navigation into a list: the elements a filter accepts, each
    /// shaped by a projection, and, with a limit, only the first <paramref name="limit"/> of them in the order of the
    /// child's key, so that the database stops reading there.
    /// </summary>
    /// <param name="collection">An expression of the collection, typed as a sequence of the child type.</param>
    /// <param name="filter">A predicate over the child type, or <see langword="null"/> when no filter applies.</param>
    /// <param name="childProjection">A projection from the child type to the child type.</param>
    /// <param name="keyNames">The names of the child type's key properties, which order a limited collection.</param>
    /// <param name="limit">The most elements to read, or <see langword="null"/> for all of them.</param>
    /// <returns>
    /// <c>Enumerable.ToList(Enumerable.Select(Enumerable.Where(collection, filter), childProjection))</c>, a list of the
    /// child type; with a limit, ordered by key and taken (<c>Take(OrderBy(...).ThenBy(...), limit)</c>) before the
    /// <c>Select</c>, the limit a parameter.
    /// </returns>
    /// <exception cref="ArgumentException">A limit is given without key names.</exception>
    /// <exception cref="ArgumentOutOfRangeException">The limit is negative.</exception>
    internal abstract Expression ProjectCollection(
        Expression collection,
        LambdaExpression? filter,
        LambdaExpression childProjection,
        IReadOnlyList<string> keyNames,
        int? limit);

    /// <summary>
    /// Makes the typed projection lambda of the child type, which <see cref="ProjectCollection"/> takes.
    /// </summary>
    /// <param name="child">The parameter of the child type.</param>
    /// <param name="body">The projected child, of the child type.</param>
    /// <returns>A lambda from the child type to the child type.</returns>
    internal abstract LambdaExpression ChildProjection(ParameterExpression child, Expression body);
}
