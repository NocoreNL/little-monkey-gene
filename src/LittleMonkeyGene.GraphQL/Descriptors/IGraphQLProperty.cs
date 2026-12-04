using System.Linq.Expressions;

namespace LittleMonkeyGene;

/// <summary>
/// A property descriptor, <see cref="GraphQLProperty{T}"/>, seen without its entity type, as the schema model holds it.
/// </summary>
internal interface IGraphQLProperty
{
    /// <summary>
    /// Gets the name of the property, as the EF Core model names it.
    /// </summary>
    string Name { get; }

    /// <summary>
    /// Gets the CLR type of the property's value.
    /// </summary>
    Type ValueType { get; }

    /// <summary>
    /// Gets a value indicating whether the descriptor can write the property, which inserts need.
    /// </summary>
    bool CanWrite { get; }

    /// <summary>
    /// Gets a value indicating whether a projection can set the property, which reads need.
    /// </summary>
    bool CanProject { get; }

    /// <summary>
    /// Gets the property read as an expression, <c>e =&gt; e.Property</c>, which projections bind.
    /// </summary>
    LambdaExpression Template { get; }

    /// <summary>
    /// Reads the property from an instance expression.
    /// </summary>
    /// <param name="instance">An expression of the entity type.</param>
    /// <returns>An expression of <see cref="ValueType"/>.</returns>
    Expression Access(Expression instance);

    /// <summary>
    /// Gives a value, converted to <see cref="ValueType"/>, as an expression that becomes a SQL parameter.
    /// </summary>
    /// <param name="value">The value, as Hot Chocolate gives it.</param>
    /// <returns>An expression of <see cref="ValueType"/>.</returns>
    /// <exception cref="GraphQLBadRequestException">The value does not fit the property.</exception>
    Expression Literal(object? value);

    /// <summary>
    /// Reads the property's value from an entity.
    /// </summary>
    /// <param name="item">The entity, of the descriptor's entity type.</param>
    /// <returns>The value, boxed.</returns>
    object? GetValue(object item);
}
