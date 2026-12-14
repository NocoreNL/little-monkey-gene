using System.Diagnostics.CodeAnalysis;
using System.Linq.Expressions;

namespace LittleMonkeyGene;

/// <summary>
/// A navigation to a single entity.
/// </summary>
/// <typeparam name="TParent">The entity type that declares the navigation.</typeparam>
/// <typeparam name="TChild">The entity type the navigation leads to.</typeparam>
internal sealed class EntityReference<TParent, [DynamicallyAccessedMembers(Trimming.EntityMembers)] TChild> : EntityNavigation<TParent>
    where TParent : class
    where TChild : class
{
    private readonly Func<TParent, TChild?> _get;
    private readonly AdapterProtocol _protocol;

    /// <summary>
    /// Initializes a new instance of the <see cref="EntityReference{TParent, TChild}"/> class.
    /// </summary>
    /// <param name="name">The name of the navigation.</param>
    /// <param name="template">The navigation as an expression, such as <c>p =&gt; p.Category</c>.</param>
    /// <param name="get">Reads the navigation, such as <c>p =&gt; p.Category</c>.</param>
    /// <param name="protocol">Makes the adapter's exception for <c>any</c> or <c>all</c> over the navigation.</param>
    internal EntityReference(string name, Expression<Func<TParent, TChild?>> template, Func<TParent, TChild?> get, AdapterProtocol protocol)
        : base(name)
    {
        ArgumentNullException.ThrowIfNull(template);
        ArgumentNullException.ThrowIfNull(get);
        ArgumentNullException.ThrowIfNull(protocol);
        Template = template;
        _get = get;
        _protocol = protocol;
        CanProject = IsSettableRead(template);
    }

    /// <inheritdoc/>
    internal override Type TargetType => typeof(TChild);

    /// <inheritdoc/>
    internal override bool IsCollection => false;

    /// <inheritdoc/>
    internal override bool CanProject { get; }

    /// <summary>
    /// Gets the navigation as an expression.
    /// </summary>
    internal Expression<Func<TParent, TChild?>> Template { get; }

    /// <inheritdoc/>
    internal override LambdaExpression ReferencePath => Template;

    /// <inheritdoc/>
    internal override Expression Access(Expression instance)
    {
        ArgumentNullException.ThrowIfNull(instance);
        return ParameterReplacer.Inline(Template, instance);
    }

    /// <inheritdoc/>
    internal override Expression Any(Expression source, Func<ParameterExpression, Expression>? body) => throw _protocol.NotACollection(Name);

    /// <inheritdoc/>
    internal override Expression All(Expression source, Func<ParameterExpression, Expression> body) => throw _protocol.NotACollection(Name);

    /// <inheritdoc/>
    internal override object? GetValue(object item)
    {
        ArgumentNullException.ThrowIfNull(item);
        return _get((TParent)item);
    }

    /// <inheritdoc/>
    internal override TResult Accept<TResult>(IEntityNavigationVisitor<TParent, TResult> visitor)
    {
        ArgumentNullException.ThrowIfNull(visitor);
        return visitor.VisitReference(this);
    }
}
