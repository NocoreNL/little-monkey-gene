using System.Linq.Expressions;

namespace LittleMonkeyGene;

/// <summary>
/// A navigation descriptor, <see cref="GraphQLNavigation{TParent}"/>, seen without its entity type, as the schema
/// model holds it.
/// </summary>
internal interface IGraphQLNavigation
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
    /// Gets a value indicating whether a projection can set the navigation, which reads need.
    /// </summary>
    bool CanProject { get; }

    /// <summary>
    /// Reads the navigation's value from an entity: the related entity or <see langword="null"/> for a reference, the
    /// related entities for a collection (<see langword="null"/> when the entity holds none).
    /// </summary>
    /// <param name="item">The entity, of the descriptor's parent type.</param>
    /// <returns>The related entity, or an <see cref="System.Collections.Generic.IEnumerable{T}"/> of them.</returns>
    object? GetValue(object item);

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
    /// <exception cref="GraphQLBadRequestException">The navigation leads to a single entity.</exception>
    Expression Any(Expression source, Func<ParameterExpression, Expression>? body);

    /// <summary>
    /// Tests whether every element of the collection the navigation leads to matches a predicate.
    /// </summary>
    /// <param name="source">The collection, as <see cref="Access"/> gives it.</param>
    /// <param name="body">Builds the predicate's body from a new parameter, an element.</param>
    /// <returns>A <see cref="bool"/> expression.</returns>
    /// <exception cref="GraphQLBadRequestException">The navigation leads to a single entity.</exception>
    Expression All(Expression source, Func<ParameterExpression, Expression> body);
}
