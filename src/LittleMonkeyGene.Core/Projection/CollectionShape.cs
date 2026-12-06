using System.Linq.Expressions;

namespace LittleMonkeyGene;

/// <summary>
/// One term a projected collection is ordered by.
/// </summary>
/// <param name="Parameter">The parameter of the child type that <paramref name="Body"/> reads.</param>
/// <param name="Body">The value to order by, over <paramref name="Parameter"/>.</param>
/// <param name="Descending">Whether the term orders descending.</param>
internal readonly record struct OrderingTerm(ParameterExpression Parameter, Expression Body, bool Descending);

/// <summary>
/// What a projected collection keeps of its elements, in which order, and which page of them it reads.
/// </summary>
/// <param name="Filter">
/// The predicate over the child type, <c>Func&lt;TChild, bool&gt;</c>: the hook filters of the elements at this place
/// and the caller's guarded filter, joined as <c>hook &amp;&amp; client</c>; <see langword="null"/> when neither applies.
/// </param>
/// <param name="Order">
/// The guarded terms of the caller's ordering keys, each key's terms as <see cref="GuardedKey.Terms"/> gives them.
/// The child's key names, which end every ordering, are not among them.
/// </param>
/// <param name="Ordered">
/// Whether the elements are ordered: <paramref name="Order"/> is not empty, or the navigation is skipped or taken,
/// whoever applies the page, so that pages are stable.
/// </param>
/// <param name="Skip">The number of elements the database skips, or <see langword="null"/> for none.</param>
/// <param name="Take">The most elements the database reads, or <see langword="null"/> for all of them.</param>
internal sealed record CollectionShape(
    LambdaExpression? Filter,
    IReadOnlyList<OrderingTerm> Order,
    bool Ordered,
    int? Skip,
    int? Take);
