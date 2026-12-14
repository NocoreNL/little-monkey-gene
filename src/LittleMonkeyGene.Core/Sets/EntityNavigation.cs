using System.Linq.Expressions;
using System.Reflection;

namespace LittleMonkeyGene;

/// <summary>
/// A navigation of an entity type both adapters expose, seen without its entity types: its shape, its expressions for
/// queries, and its value on a loaded entity. <see cref="EntitySets"/> builds one per navigation entry.
/// </summary>
internal abstract class EntityNavigation : INavigationDescriptor
{
    private protected EntityNavigation(string name)
    {
        ArgumentException.ThrowIfNullOrEmpty(name);
        Name = name;
    }

    /// <inheritdoc/>
    string INavigationDescriptor.Name => Name;

    /// <inheritdoc/>
    Type INavigationDescriptor.TargetType => TargetType;

    /// <inheritdoc/>
    bool INavigationDescriptor.IsCollection => IsCollection;

    /// <summary>
    /// Gets the name of the navigation, as the EF Core model names it.
    /// </summary>
    internal string Name { get; }

    /// <summary>
    /// Gets the entity type the navigation leads to.
    /// </summary>
    internal abstract Type TargetType { get; }

    /// <summary>
    /// Gets a value indicating whether the navigation leads to a collection rather than a single entity.
    /// </summary>
    internal abstract bool IsCollection { get; }

    /// <summary>
    /// Gets a value indicating whether a projection can set the navigation: its template reads a property with a
    /// setter on the template's own parameter, as Core's projection requires.
    /// </summary>
    internal abstract bool CanProject { get; }

    /// <summary>
    /// Gets the navigation as a lambda from the parent to the single entity it leads to; <see langword="null"/> for a
    /// collection.
    /// </summary>
    internal abstract LambdaExpression? ReferencePath { get; }

    /// <inheritdoc/>
    Expression INavigationDescriptor.Access(Expression instance) => Access(instance);

    /// <inheritdoc/>
    Expression INavigationDescriptor.Any(Expression source, Func<ParameterExpression, Expression>? body) => Any(source, body);

    /// <inheritdoc/>
    Expression INavigationDescriptor.All(Expression source, Func<ParameterExpression, Expression> body) => All(source, body);

    /// <summary>
    /// Follows the navigation from an instance expression, by the template's body with its parameter replaced.
    /// </summary>
    /// <param name="instance">An expression of the declaring entity type.</param>
    /// <returns>An expression of the target entity type, or of a sequence of it.</returns>
    internal abstract Expression Access(Expression instance);

    /// <summary>
    /// Tests whether the collection the navigation leads to has any element, or any element that matches a predicate:
    /// <c>Enumerable.Any</c> over <paramref name="source"/>.
    /// </summary>
    /// <param name="source">The collection, as <see cref="Access"/> gives it.</param>
    /// <param name="body">Builds the predicate's body from its parameter, an element; <see langword="null"/> for none.</param>
    /// <returns>A <see cref="bool"/> expression.</returns>
    /// <remarks>A navigation to a single entity throws the protocol's <see cref="AdapterProtocol.NotACollection"/>.</remarks>
    internal abstract Expression Any(Expression source, Func<ParameterExpression, Expression>? body);

    /// <summary>
    /// Tests whether every element of the collection the navigation leads to matches a predicate: <c>Enumerable.All</c>
    /// over <paramref name="source"/>.
    /// </summary>
    /// <param name="source">The collection, as <see cref="Access"/> gives it.</param>
    /// <param name="body">Builds the predicate's body from its parameter, an element.</param>
    /// <returns>A <see cref="bool"/> expression.</returns>
    /// <remarks>A navigation to a single entity throws the protocol's <see cref="AdapterProtocol.NotACollection"/>.</remarks>
    internal abstract Expression All(Expression source, Func<ParameterExpression, Expression> body);

    /// <summary>
    /// Reads the navigation's value from an entity, through the getter the generated code gives: the related entity or
    /// <see langword="null"/> for a reference, the related entities for a collection (<see langword="null"/> when the
    /// entity holds none).
    /// </summary>
    /// <param name="item">The entity, of the declaring entity type.</param>
    /// <returns>The related entity, or an <see cref="IEnumerable{T}"/> of them.</returns>
    internal abstract object? GetValue(object item);

    /// <summary>
    /// Tells whether a navigation template reads a settable property on its own parameter, after removing the
    /// reference conversion the compiler adds when a collection property is read as <see cref="IEnumerable{T}"/>; the
    /// same unwrapping as Core's projection.
    /// </summary>
    /// <param name="template">The navigation template.</param>
    /// <returns>Whether a projection can set the navigation.</returns>
    private protected static bool IsSettableRead(LambdaExpression template)
    {
        var body = template.Body;
        if (body is UnaryExpression { NodeType: ExpressionType.Convert } convert && !convert.Operand.Type.IsValueType)
        {
            body = convert.Operand;
        }

        return body is MemberExpression { Member: PropertyInfo { SetMethod: not null } } read && read.Expression == template.Parameters[0];
    }
}
