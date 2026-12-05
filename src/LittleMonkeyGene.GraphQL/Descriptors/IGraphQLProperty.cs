using System.Linq.Expressions;

namespace LittleMonkeyGene;

/// <summary>
/// A property descriptor, <see cref="GraphQLProperty{T}"/>, seen without its entity type, as the schema model holds it.
/// </summary>
internal interface IGraphQLProperty : IPropertyDescriptor
{
    /// <summary>
    /// Gets a value indicating whether a projection can set the property, which reads need.
    /// </summary>
    bool CanProject { get; }

    /// <summary>
    /// Gets the property read as an expression, <c>e =&gt; e.Property</c>, which projections bind.
    /// </summary>
    LambdaExpression Template { get; }

    /// <summary>
    /// Reads the property's value from an entity.
    /// </summary>
    /// <param name="item">The entity, of the descriptor's entity type.</param>
    /// <returns>The value, boxed.</returns>
    object? GetValue(object item);

    /// <summary>
    /// Converts a value, as Hot Chocolate or <see cref="InputLiterals.Read"/> gives it, to the property's CLR type.
    /// </summary>
    /// <param name="value">The value.</param>
    /// <returns>The value of the property's type, boxed.</returns>
    /// <exception cref="GraphQLBadRequestException">The value does not fit the property.</exception>
    object? ClrValue(object? value);
}
