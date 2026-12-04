using System.Diagnostics.CodeAnalysis;
using System.Linq.Expressions;
using System.Reflection;

namespace LittleMonkeyGene;

/// <summary>
/// A navigation to a collection of entities.
/// </summary>
/// <typeparam name="TParent">The entity type that declares the navigation.</typeparam>
/// <typeparam name="TChild">The entity type of the collection's elements.</typeparam>
public sealed class GraphQLCollection<TParent, [DynamicallyAccessedMembers(Trimming.EntityMembers)] TChild> : GraphQLNavigation<TParent>
    where TParent : class
    where TChild : class
{
    // Enumerable.Any<TChild> and Enumerable.All<TChild>, closed by the compiler in C# expression templates.
    private static readonly MethodInfo AnyMethod = ((MethodCallExpression)AnyTemplate.Body).Method;
    private static readonly MethodInfo AnyPredicateMethod = ((MethodCallExpression)AnyPredicateTemplate.Body).Method;
    private static readonly MethodInfo AllMethod = ((MethodCallExpression)AllTemplate.Body).Method;

    private readonly Func<TParent, IEnumerable<TChild>?> _get;

    /// <summary>
    /// Initializes a new instance of the <see cref="GraphQLCollection{TParent, TChild}"/> class.
    /// </summary>
    /// <param name="name">The name of the navigation.</param>
    /// <param name="template">The navigation as an expression, such as <c>c =&gt; c.Products</c>.</param>
    /// <param name="get">Reads the navigation, such as <c>c =&gt; c.Products</c>.</param>
    public GraphQLCollection(string name, Expression<Func<TParent, IEnumerable<TChild>>> template, Func<TParent, IEnumerable<TChild>?> get)
        : base(name)
    {
        ArgumentNullException.ThrowIfNull(template);
        ArgumentNullException.ThrowIfNull(get);
        Template = template;
        _get = get;
        CanProject = IsSettableRead(template);
    }

    /// <inheritdoc/>
    public override Type TargetType => typeof(TChild);

    /// <inheritdoc/>
    public override bool IsCollection => true;

    /// <inheritdoc/>
    internal override bool CanProject { get; }

    /// <summary>
    /// Gets the navigation as an expression.
    /// </summary>
    internal Expression<Func<TParent, IEnumerable<TChild>>> Template { get; }

    private static Expression<Func<IEnumerable<TChild>, bool>> AnyTemplate => source => source.Any();

    private static Expression<Func<IEnumerable<TChild>, bool>> AnyPredicateTemplate => source => source.Any(element => true);

    private static Expression<Func<IEnumerable<TChild>, bool>> AllTemplate => source => source.All(element => true);

    /// <inheritdoc/>
    internal override Expression Access(Expression instance)
    {
        ArgumentNullException.ThrowIfNull(instance);
        return ParameterReplacer.Inline(Template, instance);
    }

    /// <inheritdoc/>
    internal override object? Get(TParent item)
    {
        ArgumentNullException.ThrowIfNull(item);
        return _get(item);
    }

    /// <inheritdoc/>
    internal override Expression Any(Expression source, Func<ParameterExpression, Expression>? body)
    {
        ArgumentNullException.ThrowIfNull(source);
        return body is null
            ? Expression.Call(AnyMethod, source)
            : Expression.Call(AnyPredicateMethod, source, Predicate(body));
    }

    /// <inheritdoc/>
    internal override Expression All(Expression source, Func<ParameterExpression, Expression> body)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(body);
        return Expression.Call(AllMethod, source, Predicate(body));
    }

    private static Expression<Func<TChild, bool>> Predicate(Func<ParameterExpression, Expression> body)
    {
        // A new parameter for every lambda: the guard rewriter refuses a parameter bound by two lambdas.
        var element = Expression.Parameter(typeof(TChild), "element");
        return Expression.Lambda<Func<TChild, bool>>(body(element), element);
    }
}
