using System.Linq.Expressions;

namespace LittleMonkeyGene;

/// <summary>
/// A property descriptor of either adapter, seen without its entity type: what the exposed-model pass and the shared
/// expression mechanics need of it.
/// </summary>
internal interface IPropertyDescriptor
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
    /// Gets a value indicating whether the descriptor can write the property.
    /// </summary>
    bool CanWrite { get; }

    /// <summary>
    /// Reads the property from an instance expression.
    /// </summary>
    /// <param name="instance">An expression of the entity type.</param>
    /// <returns>An expression of <see cref="ValueType"/>.</returns>
    Expression Access(Expression instance);

    /// <summary>
    /// Gives a value, converted to <see cref="ValueType"/>, as an expression that Entity Framework Core turns into a
    /// SQL parameter: a member read on a captured closure, never a constant.
    /// </summary>
    /// <param name="value">The value, as the adapter's parser gives it.</param>
    /// <returns>An expression of <see cref="ValueType"/>.</returns>
    /// <remarks>A value that does not fit throws the adapter's own request exception, which Core never catches.</remarks>
    Expression Literal(object? value);
}
