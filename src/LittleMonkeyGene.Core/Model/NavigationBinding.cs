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
    /// Gets the type of the list <see cref="ProjectCollection"/> builds, <c>List&lt;TChild&gt;</c>.
    /// </summary>
    internal abstract Type ListType { get; }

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
    /// Projects a collection reached through this navigation into a list: the elements the shape's filter accepts,
    /// ordered by the shape's terms and then by the child's key when the shape is ordered, skipped and taken as the
    /// shape says, and each shaped by a projection, all inside the one query of the projection.
    /// </summary>
    /// <param name="collection">An expression of the collection, typed as a sequence of the child type.</param>
    /// <param name="shape">The filter, ordering and page of the collection.</param>
    /// <param name="keyNames">The names of the child type's key properties, which end the ordering of an ordered collection.</param>
    /// <param name="childProjection">A projection from the child type to the child type.</param>
    /// <returns>
    /// <c>Enumerable.ToList(Enumerable.Select(source, childProjection))</c>, a list of the child type, where
    /// <c>source</c> is the collection filtered with <c>Where</c>, ordered with <c>OrderBy</c> and <c>ThenBy</c> (or
    /// their descending forms) over each term converted to <see cref="object"/> and then over every key name
    /// ascending, then <c>Skip</c> and <c>Take</c>, each part only when the shape asks for it; skip and take are
    /// parameters.
    /// </returns>
    /// <exception cref="ArgumentException">
    /// The shape is ordered but no key names are given, or it is skipped or taken without being ordered.
    /// </exception>
    internal abstract Expression ProjectCollection(
        Expression collection,
        CollectionShape shape,
        IReadOnlyList<string> keyNames,
        LambdaExpression childProjection);

    /// <summary>
    /// Counts the elements of a collection reached through this navigation that a filter accepts.
    /// </summary>
    /// <param name="collection">An expression of the collection, typed as a sequence of the child type.</param>
    /// <param name="filter">The combined filter of the collection, <c>Func&lt;TChild, bool&gt;</c>, or <see langword="null"/> for none.</param>
    /// <returns><c>Enumerable.Count(source)</c> of type <see cref="int"/>, where <c>source</c> is the collection filtered with <c>Where</c> when there is a filter.</returns>
    internal abstract Expression CountCollection(Expression collection, LambdaExpression? filter);

    /// <summary>
    /// Places the filters of every entity a caller's filter over the child type reaches inside it, as for a root
    /// <c>Where</c>.
    /// </summary>
    /// <param name="session">The operation's prepared guard session, to which the filter was added.</param>
    /// <param name="filter">The caller's filter, <c>Expression&lt;Func&lt;TChild, bool&gt;&gt;</c>.</param>
    /// <param name="path">The place of the child entity, as the filter was added.</param>
    /// <returns>The guarded filter, of the same delegate type.</returns>
    internal abstract LambdaExpression GuardFilter(GuardSession session, LambdaExpression filter, IReadOnlyList<NavigationHop> path);

    /// <summary>
    /// Makes the typed predicate lambda of the child type, as <see cref="FilterCollection"/> takes it.
    /// </summary>
    /// <param name="child">The parameter of the child type.</param>
    /// <param name="body">The condition, of type <see cref="bool"/>.</param>
    /// <returns>A lambda from the child type to <see cref="bool"/>.</returns>
    internal abstract LambdaExpression ChildPredicate(ParameterExpression child, Expression body);

    /// <summary>
    /// Makes the typed projection lambda of the child type, which <see cref="ProjectCollection"/> takes.
    /// </summary>
    /// <param name="child">The parameter of the child type.</param>
    /// <param name="body">The projected child, of the child type.</param>
    /// <returns>A lambda from the child type to the child type.</returns>
    internal abstract LambdaExpression ChildProjection(ParameterExpression child, Expression body);
}
