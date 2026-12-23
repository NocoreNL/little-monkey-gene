using System.Linq.Expressions;

namespace LittleMonkeyGene;

/// <summary>
/// Declares where a filter applies: either by listing places (<see cref="AtRoot"/>, <c>Via</c>) or by listing
/// exceptions (<see cref="ExceptRoot"/>, <c>Except</c>), in which case it applies everywhere else.
/// </summary>
/// <typeparam name="T">The entity type the filter applies to.</typeparam>
public sealed class FilterScope<T>
    where T : class
{
    private readonly List<NavigationHop> _hops = [];
    private readonly List<string> _errors = [];
    private bool _root;
    private bool _inclusion;
    private bool _exclusion;

    /// <summary>
    /// Initializes a new instance of the <see cref="FilterScope{T}"/> class. Only the library creates one.
    /// </summary>
    internal FilterScope()
    {
    }

    /// <summary>
    /// Applies the filter where the entity is the root of the request.
    /// </summary>
    /// <returns>This scope.</returns>
    public FilterScope<T> AtRoot()
    {
        _inclusion = true;
        _root = true;
        return this;
    }

    /// <summary>
    /// Applies the filter where the entity is reached through a reference navigation.
    /// </summary>
    /// <typeparam name="TParent">The entity type that declares the navigation.</typeparam>
    /// <param name="reference">The navigation property, such as <c>line =&gt; line.Product</c>.</param>
    /// <returns>This scope.</returns>
    public FilterScope<T> Via<TParent>(Expression<Func<TParent, T?>> reference)
        where TParent : class
        => Add(typeof(TParent), reference, exclusion: false);

    /// <summary>
    /// Applies the filter where the entity is reached through a collection navigation.
    /// </summary>
    /// <typeparam name="TParent">The entity type that declares the navigation.</typeparam>
    /// <param name="collection">The navigation property, such as <c>category =&gt; category.Products</c>.</param>
    /// <returns>This scope.</returns>
    public FilterScope<T> Via<TParent>(Expression<Func<TParent, IEnumerable<T>>> collection)
        where TParent : class
        => Add(typeof(TParent), collection, exclusion: false);

    /// <summary>
    /// Applies the filter everywhere except where the entity is the root of the request.
    /// </summary>
    /// <returns>This scope.</returns>
    public FilterScope<T> ExceptRoot()
    {
        _exclusion = true;
        _root = true;
        return this;
    }

    /// <summary>
    /// Applies the filter everywhere except where the entity is reached through a reference navigation.
    /// </summary>
    /// <typeparam name="TParent">The entity type that declares the navigation.</typeparam>
    /// <param name="reference">The navigation property, such as <c>line =&gt; line.Product</c>.</param>
    /// <returns>This scope.</returns>
    public FilterScope<T> Except<TParent>(Expression<Func<TParent, T?>> reference)
        where TParent : class
        => Add(typeof(TParent), reference, exclusion: true);

    /// <summary>
    /// Applies the filter everywhere except where the entity is reached through a collection navigation.
    /// </summary>
    /// <typeparam name="TParent">The entity type that declares the navigation.</typeparam>
    /// <param name="collection">The navigation property, such as <c>category =&gt; category.Products</c>.</param>
    /// <returns>This scope.</returns>
    public FilterScope<T> Except<TParent>(Expression<Func<TParent, IEnumerable<T>>> collection)
        where TParent : class
        => Add(typeof(TParent), collection, exclusion: true);

    /// <summary>
    /// Produces the declared scope.
    /// </summary>
    /// <returns>The scope definition.</returns>
    /// <exception cref="InvalidOperationException">Nothing was listed, places and exceptions were mixed, or a lambda is not a plain property access.</exception>
    public ScopeDefinition Build()
    {
        if (_inclusion && _exclusion)
        {
            _errors.Add("it mixes places (AtRoot, Via) with exceptions (ExceptRoot, Except)");
        }
        else if (!_inclusion && !_exclusion)
        {
            _errors.Add("it lists nothing; remove IScoped to apply the filter everywhere");
        }

        if (_errors.Count > 0)
        {
            throw new InvalidOperationException(
                $"The scope of a filter for {typeof(T).Name} is not valid: {string.Join("; ", _errors)}.");
        }

        return new ScopeDefinition(_exclusion, _root, _hops.ToArray());
    }

    private FilterScope<T> Add(Type parent, LambdaExpression navigation, bool exclusion)
    {
        ArgumentNullException.ThrowIfNull(navigation);
        if (exclusion)
        {
            _exclusion = true;
        }
        else
        {
            _inclusion = true;
        }

        var body = navigation.Body;
        while (body is UnaryExpression { NodeType: ExpressionType.Convert or ExpressionType.TypeAs } convert)
        {
            body = convert.Operand;
        }

        if (body is MemberExpression member && member.Expression == navigation.Parameters[0])
        {
            _hops.Add(new NavigationHop(parent, member.Member.Name));
        }
        else
        {
            _errors.Add($"'{navigation}' is not a plain property access on {parent.Name}");
        }

        return this;
    }
}
