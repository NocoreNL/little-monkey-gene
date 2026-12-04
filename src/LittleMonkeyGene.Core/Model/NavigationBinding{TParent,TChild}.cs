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

    // Enumerable.OrderBy<TChild, object>, Enumerable.ThenBy<TChild, object> and Enumerable.Take<TChild>, which order a
    // limited collection by key and stop reading it at the limit; closed the same way.
    private static readonly MethodInfo OrderByMethod = ((MethodCallExpression)OrderByTemplate().Body).Method;
    private static readonly MethodInfo ThenByMethod = ((MethodCallExpression)ThenByTemplate().Body).Method;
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
        LambdaExpression? filter,
        LambdaExpression childProjection,
        IReadOnlyList<string> keyNames,
        int? limit)
    {
        ArgumentNullException.ThrowIfNull(keyNames);
        var source = filter is null ? collection : FilterCollection(collection, filter);
        if (limit is { } take)
        {
            ArgumentOutOfRangeException.ThrowIfNegative(take, nameof(limit));
            if (keyNames.Count == 0)
            {
                throw new ArgumentException("A limited collection is ordered by key, so its key names are needed.", nameof(keyNames));
            }

            // Ordered by key so that the elements read are always the same ones, and taken before the projection so
            // that the database reads no more than the limit per parent. The limit is a parameter, as every value is.
            source = Expression.Call(OrderByMethod, source, KeySelector(keyNames[0]));
            foreach (var name in keyNames.Skip(1))
            {
                source = Expression.Call(ThenByMethod, source, KeySelector(name));
            }

            source = Expression.Call(TakeMethod, source, Literals.Of(take));
        }

        var projected = Expression.Call(SelectMethod, source, (Expression<Func<TChild, TChild>>)childProjection);
        return Expression.Call(ToListMethod, projected);
    }

    internal override LambdaExpression ChildProjection(ParameterExpression child, Expression body)
        => Expression.Lambda<Func<TChild, TChild>>(body, child);

    private static Expression<Func<IEnumerable<TChild>, List<TChild>>> ToListTemplate() => source => source.ToList();

    private static Expression<Func<IEnumerable<TChild>, IOrderedEnumerable<TChild>>> OrderByTemplate()
        => source => source.OrderBy(child => (object)child);

    private static Expression<Func<IOrderedEnumerable<TChild>, IOrderedEnumerable<TChild>>> ThenByTemplate()
        => source => source.ThenBy(child => (object)child);

    private static Expression<Func<TChild, object>> PropertyTemplate() => child => EF.Property<object>(child, string.Empty);

    private static Expression<Func<TChild, object>> KeySelector(string name)
    {
        var child = Expression.Parameter(typeof(TChild), "k");
        return Expression.Lambda<Func<TChild, object>>(Expression.Call(PropertyMethod, child, Expression.Constant(name)), child);
    }

    private static MethodInfo MethodOf(Expression<Func<IEnumerable<TChild>, IEnumerable<TChild>>> template)
        => ((MethodCallExpression)template.Body).Method;
}
