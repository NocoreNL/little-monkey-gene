using System.Diagnostics.CodeAnalysis;
using System.Linq.Expressions;

namespace LittleMonkeyGene;

/// <summary>
/// A navigation to a single entity.
/// </summary>
/// <typeparam name="TParent">The entity type that declares the navigation.</typeparam>
/// <typeparam name="TChild">The entity type the navigation leads to.</typeparam>
internal sealed class GraphQLReference<TParent, [DynamicallyAccessedMembers(Trimming.EntityMembers)] TChild> : GraphQLNavigation<TParent>
    where TParent : class
    where TChild : class
{
    private readonly Func<TParent, TChild?> _get;

    /// <summary>
    /// Initializes a new instance of the <see cref="GraphQLReference{TParent, TChild}"/> class.
    /// </summary>
    /// <param name="name">The name of the navigation.</param>
    /// <param name="template">The navigation as an expression, such as <c>p =&gt; p.Category</c>.</param>
    /// <param name="get">Reads the navigation, such as <c>p =&gt; p.Category</c>.</param>
    internal GraphQLReference(string name, Expression<Func<TParent, TChild?>> template, Func<TParent, TChild?> get)
        : base(name)
    {
        ArgumentNullException.ThrowIfNull(template);
        ArgumentNullException.ThrowIfNull(get);
        Template = template;
        _get = get;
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
    internal override Expression Any(Expression source, Func<ParameterExpression, Expression>? body) => throw NotACollection();

    /// <inheritdoc/>
    internal override Expression All(Expression source, Func<ParameterExpression, Expression> body) => throw NotACollection();

    private GraphQLBadRequestException NotACollection()
        => new($"The navigation '{Name}' leads to a single entity, not a collection.");
}
