using System.Linq.Expressions;

namespace LittleMonkeyGene;

/// <summary>
/// A navigation descriptor of either adapter, seen without its entity types: what the exposed-model pass and the
/// shared expression mechanics need of it.
/// </summary>
internal interface INavigationDescriptor
{
    /// <summary>
    /// Gets the name of the navigation, as the EF Core model names it.
    /// </summary>
    string Name { get; }

    /// <summary>
    /// Gets the entity type the navigation leads to.
    /// </summary>
    Type TargetType { get; }

    /// <summary>
    /// Gets a value indicating whether the navigation leads to a collection rather than a single entity.
    /// </summary>
    bool IsCollection { get; }

    /// <summary>
    /// Follows the navigation from an instance expression.
    /// </summary>
    /// <param name="instance">An expression of the declaring entity type.</param>
    /// <returns>An expression of the target entity type, or of a sequence of it.</returns>
    Expression Access(Expression instance);

    /// <summary>
    /// Tests whether the collection the navigation leads to has any element, or any element that matches a predicate.
    /// </summary>
    /// <param name="source">The collection, as <see cref="Access"/> gives it.</param>
    /// <param name="body">Builds the predicate's body from a new parameter, an element; <see langword="null"/> for none.</param>
    /// <returns>A <see cref="bool"/> expression.</returns>
    /// <remarks>A navigation to a single entity throws the adapter's own request exception.</remarks>
    Expression Any(Expression source, Func<ParameterExpression, Expression>? body);

    /// <summary>
    /// Tests whether every element of the collection the navigation leads to matches a predicate.
    /// </summary>
    /// <param name="source">The collection, as <see cref="Access"/> gives it.</param>
    /// <param name="body">Builds the predicate's body from a new parameter, an element.</param>
    /// <returns>A <see cref="bool"/> expression.</returns>
    /// <remarks>A navigation to a single entity throws the adapter's own request exception.</remarks>
    Expression All(Expression source, Func<ParameterExpression, Expression> body);
}
