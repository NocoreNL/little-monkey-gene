using System.Linq.Expressions;

namespace LittleMonkeyGene;

/// <summary>
/// One step of a query description that carries a caller's lambda: a filter or an ordering key. The step keeps the
/// lambda as written and applies it guarded, with the filters of every entity it reaches placed inside it. Steps
/// with a second type argument are created by generic methods of <see cref="ApiQuery{T}"/>, so the compiler closes
/// them at the caller's call site.
/// </summary>
/// <typeparam name="T">The entity type the step applies to.</typeparam>
internal abstract class QueryStep<T>
    where T : class
{
    /// <summary>
    /// Adds the caller's lambda to the guard session before it is prepared, which checks it before any hook runs.
    /// </summary>
    /// <param name="session">The operation's guard session, not yet prepared.</param>
    /// <param name="basePath">The place of the lambda's entity.</param>
    internal abstract void AddTo(GuardSession session, IReadOnlyList<NavigationHop> basePath);

    /// <summary>
    /// Applies the guarded lambda to a query.
    /// </summary>
    /// <param name="source">The query so far; ordered when the step continues an ordering.</param>
    /// <param name="session">The prepared guard session of the operation.</param>
    /// <param name="basePath">The place of the lambda's entity, as it was added to the session.</param>
    /// <returns>The query with the step applied.</returns>
    internal abstract IQueryable<T> Apply(IQueryable<T> source, GuardSession session, IReadOnlyList<NavigationHop> basePath);

    /// <summary>
    /// A <c>Where</c>: added with AND to everything before it.
    /// </summary>
    /// <param name="predicate">The caller's predicate.</param>
    internal sealed class Filter(Expression<Func<T, bool>> predicate) : QueryStep<T>
    {
        /// <inheritdoc/>
        internal override void AddTo(GuardSession session, IReadOnlyList<NavigationHop> basePath) => session.Add(predicate, basePath);

        /// <inheritdoc/>
        internal override IQueryable<T> Apply(IQueryable<T> source, GuardSession session, IReadOnlyList<NavigationHop> basePath)
            => QueryOperators.Where(source, session.GuardPredicate(predicate, basePath));
    }

    /// <summary>
    /// An ordering key. When the key reads references that can be hidden, rows whose references are visible or
    /// missing come first, always ascending, so a hidden value never decides a position. When the key can be null,
    /// null comes first ascending and last descending, whatever the provider's own rule. Then the guarded key orders
    /// in the direction the caller asked.
    /// </summary>
    /// <typeparam name="TKey">The type of the key, as the caller declared it.</typeparam>
    /// <param name="key">The caller's key.</param>
    /// <param name="descending">Whether the key orders descending.</param>
    /// <param name="then">Whether the key continues an earlier ordering (<c>ThenBy</c>) rather than starting one.</param>
    internal sealed class Ordering<TKey>(Expression<Func<T, TKey>> key, bool descending, bool then) : QueryStep<T>
    {
        /// <inheritdoc/>
        internal override void AddTo(GuardSession session, IReadOnlyList<NavigationHop> basePath) => session.AddKey(key, basePath);

        /// <inheritdoc/>
        internal override IQueryable<T> Apply(IQueryable<T> source, GuardSession session, IReadOnlyList<NavigationHop> basePath)
        {
            var guarded = session.GuardKey(key, basePath);
            var value = key.Update(guarded.KeyBody(typeof(TKey)), key.Parameters);
            var ordered = then ? (IOrderedQueryable<T>)source : null;
            if (guarded.Rank is { } rank)
            {
                ordered = Order(source, ordered, Expression.Lambda<Func<T, int>>(rank, key.Parameters), descending: false);
            }

            if (guarded.NullRank is { } nullRank)
            {
                ordered = Order(source, ordered, Expression.Lambda<Func<T, int>>(nullRank, key.Parameters), descending);
            }

            return Order(source, ordered, value, descending);
        }

        /// <summary>
        /// Orders by one more key: starts the ordering when there is none yet, and continues it otherwise.
        /// </summary>
        private static IOrderedQueryable<T> Order<TValue>(
            IQueryable<T> source, IOrderedQueryable<T>? ordered, Expression<Func<T, TValue>> key, bool descending)
            => ordered is null
                ? descending ? QueryOperators.OrderByDescending(source, key) : QueryOperators.OrderBy(source, key)
                : descending ? QueryOperators.ThenByDescending(ordered, key) : QueryOperators.ThenBy(ordered, key);
    }
}
