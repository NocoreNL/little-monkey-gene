using System.Linq.Expressions;
using System.Reflection;
using Microsoft.EntityFrameworkCore;

namespace LittleMonkeyGene;

/// <summary>
/// A navigation whose parent and child types are fixed where the model is built, so that following it needs no
/// generic method to be constructed at run time.
/// </summary>
/// <typeparam name="TParent">The entity type that declares the navigation.</typeparam>
/// <typeparam name="TChild">The entity type the navigation leads to.</typeparam>
internal sealed class NavigationBinding<TParent, TChild> : NavigationBinding
    where TParent : class
    where TChild : class
{
    // Enumerable.Where<TChild>, closed by the compiler from a template rather than constructed at run time.
    private static readonly MethodInfo WhereMethod = MethodOf(source => source.Where(child => true));

    // Enumerable.Select<TChild, TChild> and Enumerable.ToList<TChild>, closed the same way.
    private static readonly MethodInfo SelectMethod = MethodOf(source => source.Select(child => child));
    private static readonly MethodInfo ToListMethod = ((MethodCallExpression)ToListTemplate().Body).Method;

    // Enumerable.OrderBy<TChild, object>, Enumerable.ThenBy<TChild, object>, their descending forms, Enumerable.Skip<TChild>
    // and Enumerable.Take<TChild>, which order a collection by its terms and key and read one page of it; closed the
    // same way.
    private static readonly MethodInfo OrderByMethod = ((MethodCallExpression)OrderByTemplate().Body).Method;
    private static readonly MethodInfo OrderByDescendingMethod = ((MethodCallExpression)OrderByDescendingTemplate().Body).Method;
    private static readonly MethodInfo ThenByMethod = ((MethodCallExpression)ThenByTemplate().Body).Method;
    private static readonly MethodInfo ThenByDescendingMethod = ((MethodCallExpression)ThenByDescendingTemplate().Body).Method;
    private static readonly MethodInfo CountMethod = ((MethodCallExpression)CountTemplate().Body).Method;
    private static readonly MethodInfo SkipMethod = MethodOf(source => source.Skip(0));
    private static readonly MethodInfo TakeMethod = MethodOf(source => source.Take(0));

    // EF.Property<object>, which reads a key property by name on an entity of any type, closed the same way.
    private static readonly MethodInfo PropertyMethod = ((MethodCallExpression)PropertyTemplate().Body).Method;

    private readonly Expression<Func<TParent, IEnumerable<TChild>>>? _collection;
    private readonly Expression<Func<TParent, TChild>>? _reference;

    internal NavigationBinding(string name, Expression<Func<TParent, IEnumerable<TChild>>> collection)
    {
        Name = name;
        _collection = collection;
    }

    internal NavigationBinding(string name, Expression<Func<TParent, TChild>> reference)
    {
        Name = name;
        _reference = reference;
    }

    internal override string Name { get; }

    internal override Type ParentType => typeof(TParent);

    internal override Type ChildType => typeof(TChild);

    internal override bool IsCollection => _collection is not null;

    internal override Type ListType => typeof(List<TChild>);

    internal override IQueryable Navigate(IQueryable parents)
    {
        var source = (IQueryable<TParent>)parents;

        // A missing reference is not an entity: parents without one contribute nothing.
        return _collection is not null
            ? QueryOperators.SelectMany(source, _collection)
            : QueryOperators.Where(QueryOperators.Select(source, _reference!), child => child != null);
    }

    internal override Expression FilterCollection(Expression collection, LambdaExpression filter)
        => Expression.Call(WhereMethod, collection, (Expression<Func<TChild, bool>>)filter);

    internal override Expression Access(Expression parent)
        => ParameterReplacer.Inline((LambdaExpression?)_collection ?? _reference!, parent);

    internal override Expression ProjectCollection(
        Expression collection,
        CollectionShape shape,
        IReadOnlyList<string> keyNames,
        LambdaExpression childProjection)
    {
        ArgumentNullException.ThrowIfNull(shape);
        ArgumentNullException.ThrowIfNull(keyNames);
        var source = shape.Filter is null ? collection : FilterCollection(collection, shape.Filter);
        if (shape.Ordered)
        {
            if (keyNames.Count == 0)
            {
                throw new ArgumentException("An ordered collection ends its ordering with the key, so its key names are needed.", nameof(keyNames));
            }

            // The caller's terms first, then the key, so that the elements come in the same order every time and a
            // page is always the same one.
            var first = true;
            foreach (var term in shape.Order)
            {
                var body = term.Body.Type == typeof(object) ? term.Body : Expression.Convert(term.Body, typeof(object));
                source = Order(source, Expression.Lambda<Func<TChild, object>>(body, term.Parameter), term.Descending, first);
                first = false;
            }

            foreach (var name in keyNames)
            {
                source = Order(source, KeySelector(name), descending: false, first);
                first = false;
            }
        }
        else if (shape.Skip is not null || shape.Take is not null)
        {
            throw new ArgumentException("A skipped or taken collection must be ordered, so that its pages are stable.", nameof(shape));
        }

        // Skip and take are parameters, as every value is; the database reads no more than the page per parent.
        if (shape.Skip is { } skip)
        {
            source = Expression.Call(SkipMethod, source, Literals.Of(skip));
        }

        if (shape.Take is { } take)
        {
            source = Expression.Call(TakeMethod, source, Literals.Of(take));
        }

        var projected = Expression.Call(SelectMethod, source, (Expression<Func<TChild, TChild>>)childProjection);
        return Expression.Call(ToListMethod, projected);
    }

    internal override Expression CountCollection(Expression collection, LambdaExpression? filter)
        => Expression.Call(CountMethod, filter is null ? collection : FilterCollection(collection, filter));

    internal override LambdaExpression GuardFilter(GuardSession session, LambdaExpression filter, IReadOnlyList<NavigationHop> path)
    {
        ArgumentNullException.ThrowIfNull(session);
        return session.GuardPredicate((Expression<Func<TChild, bool>>)filter, path);
    }

    internal override LambdaExpression ChildPredicate(ParameterExpression child, Expression body)
        => Expression.Lambda<Func<TChild, bool>>(body, child);

    internal override LambdaExpression ChildProjection(ParameterExpression child, Expression body)
        => Expression.Lambda<Func<TChild, TChild>>(body, child);

    private static Expression<Func<IEnumerable<TChild>, int>> CountTemplate() => source => source.Count();

    private static Expression<Func<IEnumerable<TChild>, List<TChild>>> ToListTemplate() => source => source.ToList();

    private static Expression<Func<IEnumerable<TChild>, IOrderedEnumerable<TChild>>> OrderByTemplate()
        => source => source.OrderBy(child => (object)child);

    private static Expression<Func<IEnumerable<TChild>, IOrderedEnumerable<TChild>>> OrderByDescendingTemplate()
        => source => source.OrderByDescending(child => (object)child);

    private static Expression<Func<IOrderedEnumerable<TChild>, IOrderedEnumerable<TChild>>> ThenByTemplate()
        => source => source.ThenBy(child => (object)child);

    private static Expression<Func<IOrderedEnumerable<TChild>, IOrderedEnumerable<TChild>>> ThenByDescendingTemplate()
        => source => source.ThenByDescending(child => (object)child);

    // Orders by one more key: starts the ordering on the first key, and continues it after that.
    private static MethodCallExpression Order(Expression source, Expression<Func<TChild, object>> key, bool descending, bool first)
        => Expression.Call(
            first ? descending ? OrderByDescendingMethod : OrderByMethod : descending ? ThenByDescendingMethod : ThenByMethod,
            source,
            key);

    private static Expression<Func<TChild, object>> PropertyTemplate() => child => EF.Property<object>(child, string.Empty);

    private static Expression<Func<TChild, object>> KeySelector(string name)
    {
        var child = Expression.Parameter(typeof(TChild), "k");
        return Expression.Lambda<Func<TChild, object>>(Expression.Call(PropertyMethod, child, Expression.Constant(name)), child);
    }

    private static MethodInfo MethodOf(Expression<Func<IEnumerable<TChild>, IEnumerable<TChild>>> template)
        => ((MethodCallExpression)template.Body).Method;
}
