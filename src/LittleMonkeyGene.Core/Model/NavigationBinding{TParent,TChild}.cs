using System.Linq.Expressions;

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
        return _collection is not null
            ? QueryOperators.SelectMany(source, _collection)
            : QueryOperators.Select(source, _reference!);
    }
}
