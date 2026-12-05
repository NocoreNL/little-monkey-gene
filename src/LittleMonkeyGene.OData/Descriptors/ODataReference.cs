using System.Diagnostics.CodeAnalysis;
using System.Linq.Expressions;

namespace LittleMonkeyGene;

/// <summary>
/// A navigation to a single entity.
/// </summary>
/// <typeparam name="TParent">The entity type that declares the navigation.</typeparam>
/// <typeparam name="TChild">The entity type the navigation leads to.</typeparam>
internal sealed class ODataReference<TParent, [DynamicallyAccessedMembers(Trimming.EntityMembers)] TChild> : ODataNavigation<TParent>
    where TParent : class
    where TChild : class
{
    /// <summary>
    /// Initializes a new instance of the <see cref="ODataReference{TParent, TChild}"/> class.
    /// </summary>
    /// <param name="name">The name of the navigation.</param>
    /// <param name="template">The navigation as an expression, such as <c>p =&gt; p.Category</c>.</param>
    internal ODataReference(string name, Expression<Func<TParent, TChild?>> template)
        : base(name)
    {
        ArgumentNullException.ThrowIfNull(template);
        Template = template;
    }

    /// <inheritdoc/>
    internal override Type TargetType => typeof(TChild);

    /// <inheritdoc/>
    internal override bool IsCollection => false;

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
    internal override Expression Any(Expression source, Func<ParameterExpression, Expression>? body) => throw NotACollection();

    /// <inheritdoc/>
    internal override Expression All(Expression source, Func<ParameterExpression, Expression> body) => throw NotACollection();

    /// <inheritdoc/>
    internal override Task AcceptAsync(IODataNavigationVisitor<TParent> visitor)
    {
        ArgumentNullException.ThrowIfNull(visitor);
        return visitor.VisitReferenceAsync(this);
    }

    private ODataRequestException NotACollection()
        => ODataRequestException.BadRequest($"$filter: the navigation '{Name}' leads to a single entity, not a collection.");
}
