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
}
