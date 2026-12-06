using System.Diagnostics.CodeAnalysis;
using System.Linq.Expressions;

namespace LittleMonkeyGene;

/// <summary>
/// A navigation to a collection of entities.
/// </summary>
/// <typeparam name="TParent">The entity type that declares the navigation.</typeparam>
/// <typeparam name="TChild">The entity type of the collection's elements.</typeparam>
internal sealed class ODataCollection<TParent, [DynamicallyAccessedMembers(Trimming.EntityMembers)] TChild> : ODataNavigation<TParent>
    where TParent : class
    where TChild : class
{
    private readonly Func<TParent, IEnumerable<TChild>?> _get;

    /// <summary>
    /// Initializes a new instance of the <see cref="ODataCollection{TParent, TChild}"/> class.
    /// </summary>
    /// <param name="name">The name of the navigation.</param>
    /// <param name="template">The navigation as an expression, such as <c>c =&gt; c.Products</c>.</param>
    /// <param name="get">Reads the navigation; <see langword="null"/> to compile <paramref name="template"/> for it.</param>
    internal ODataCollection(string name, Expression<Func<TParent, IEnumerable<TChild>>> template, Func<TParent, IEnumerable<TChild>?>? get = null)
        : base(name)
    {
        ArgumentNullException.ThrowIfNull(template);
        Template = template;
        _get = get ?? template.Compile();
        ProjectionProblem = ProjectionBuilder.NavigationProblem(template.Body, template.Parameters[0], typeof(List<TChild>));
    }

    /// <inheritdoc/>
    internal override Type TargetType => typeof(TChild);

    /// <inheritdoc/>
    internal override bool IsCollection => true;

    /// <summary>
    /// Gets the navigation as an expression.
    /// </summary>
    internal Expression<Func<TParent, IEnumerable<TChild>>> Template { get; }

    /// <inheritdoc/>
    internal override string? ProjectionProblem { get; }

    /// <inheritdoc/>
    internal override LambdaExpression? ReferencePath => null;

    /// <inheritdoc/>
    internal override Expression Access(Expression instance)
    {
        ArgumentNullException.ThrowIfNull(instance);
        return ParameterReplacer.Inline(Template, instance);
    }

    /// <inheritdoc/>
    internal override Expression Any(Expression source, Func<ParameterExpression, Expression>? body)
        => CollectionQuantifier<TChild>.Any(source, body);

    /// <inheritdoc/>
    internal override Expression All(Expression source, Func<ParameterExpression, Expression> body)
        => CollectionQuantifier<TChild>.All(source, body);

    /// <inheritdoc/>
    internal override Task AcceptAsync(IODataNavigationVisitor<TParent> visitor)
    {
        ArgumentNullException.ThrowIfNull(visitor);
        return visitor.VisitCollectionAsync(this);
    }

    /// <inheritdoc/>
    internal override TResult Accept<TResult>(IODataNavigationVisitor<TParent, TResult> visitor)
    {
        ArgumentNullException.ThrowIfNull(visitor);
        return visitor.VisitCollection(this);
    }

    /// <inheritdoc/>
    internal override object? GetBoxed(object item)
    {
        ArgumentNullException.ThrowIfNull(item);
        return _get((TParent)item);
    }
}
