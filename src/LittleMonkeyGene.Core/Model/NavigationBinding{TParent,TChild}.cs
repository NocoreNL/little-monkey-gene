using System.Linq.Expressions;
using System.Reflection;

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

    internal override Expression ProjectCollection(Expression collection, LambdaExpression? filter, LambdaExpression childProjection)
    {
        var source = filter is null ? collection : FilterCollection(collection, filter);
        var projected = Expression.Call(SelectMethod, source, (Expression<Func<TChild, TChild>>)childProjection);
        return Expression.Call(ToListMethod, projected);
    }

    internal override LambdaExpression ChildProjection(ParameterExpression child, Expression body)
        => Expression.Lambda<Func<TChild, TChild>>(body, child);

    private static Expression<Func<IEnumerable<TChild>, List<TChild>>> ToListTemplate() => source => source.ToList();

    private static MethodInfo MethodOf(Expression<Func<IEnumerable<TChild>, IEnumerable<TChild>>> template)
        => ((MethodCallExpression)template.Body).Method;
}
