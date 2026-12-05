using System.Linq.Expressions;

namespace LittleMonkeyGene;

/// <summary>
/// A scalar property of an entity type the GraphQL adapter exposes.
/// </summary>
/// <typeparam name="T">The type that declares the property.</typeparam>
internal abstract class GraphQLProperty<T> : IGraphQLProperty
    where T : class
{
    private protected GraphQLProperty(string name)
    {
        ArgumentException.ThrowIfNullOrEmpty(name);
        Name = name;
    }

    /// <inheritdoc/>
    string IPropertyDescriptor.Name => Name;

    /// <inheritdoc/>
    Type IPropertyDescriptor.ValueType => ValueType;

    /// <inheritdoc/>
    bool IPropertyDescriptor.CanWrite => CanWrite;

    /// <inheritdoc/>
    LambdaExpression IGraphQLProperty.Template => Template;

    /// <inheritdoc/>
    bool IGraphQLProperty.CanProject => CanProject;

    /// <summary>
    /// Gets the name of the property, as the EF Core model names it.
    /// </summary>
    internal string Name { get; }

    /// <summary>
    /// Gets the CLR type of the property's value.
    /// </summary>
    internal abstract Type ValueType { get; }

    /// <summary>
    /// Gets a value indicating whether the property has a setter the descriptor can call, which inserts need.
    /// </summary>
    internal abstract bool CanWrite { get; }

    /// <summary>
    /// Gets the property read as an expression, <c>e =&gt; e.Property</c>, which projections bind.
    /// </summary>
    internal abstract LambdaExpression Template { get; }

    /// <summary>
    /// Gets a value indicating whether <see cref="Template"/> reads a property with a setter on its parameter, so
    /// that a projection can set it.
    /// </summary>
    internal abstract bool CanProject { get; }

    /// <inheritdoc/>
    Expression IPropertyDescriptor.Access(Expression instance) => Access(instance);

    /// <inheritdoc/>
    Expression IPropertyDescriptor.Literal(object? value) => Literal(value);

    /// <inheritdoc/>
    object? IGraphQLProperty.GetValue(object item) => Get((T)item);

    /// <inheritdoc/>
    object? IGraphQLProperty.ClrValue(object? value) => ClrValue(value);

    /// <summary>
    /// Reads the property from an instance expression, by the template's body with its parameter replaced.
    /// </summary>
    /// <param name="instance">An expression of type <typeparamref name="T"/>.</param>
    /// <returns>An expression of type <see cref="ValueType"/>.</returns>
    internal abstract Expression Access(Expression instance);

    /// <summary>
    /// Gives a value, converted to <see cref="ValueType"/>, as an expression that Entity Framework Core turns into a
    /// SQL parameter: a member read on a captured closure, never a constant.
    /// </summary>
    /// <param name="value">The value, as Hot Chocolate gives it.</param>
    /// <returns>An expression of type <see cref="ValueType"/>.</returns>
    /// <exception cref="GraphQLBadRequestException">The value does not fit the property.</exception>
    internal abstract Expression Literal(object? value);

    /// <summary>
    /// Orders a query by this property. A property that can be null is ordered first by its null rank,
    /// <c>e =&gt; e.Property == null ? 0 : 1</c>, in the same direction, so that null comes before every value
    /// ascending and after every value descending on every provider, as <see cref="KeysetPredicate"/> expects.
    /// </summary>
    /// <param name="query">The query.</param>
    /// <param name="descending">Whether to order descending.</param>
    /// <param name="then">Whether to add to an earlier ordering rather than replace it.</param>
    /// <param name="nullable">Whether the EF Core model allows the property to be null, which adds the null rank.</param>
    /// <returns>The ordered query.</returns>
    internal abstract ApiQuery<T> Order(ApiQuery<T> query, bool descending, bool then, bool nullable);

    /// <summary>
    /// Reads the property's value from an item.
    /// </summary>
    /// <param name="item">The item.</param>
    /// <returns>The value, boxed.</returns>
    internal abstract object? Get(T item);

    /// <summary>
    /// Writes a value, converted to <see cref="ValueType"/>, to an item.
    /// </summary>
    /// <param name="item">The item.</param>
    /// <param name="value">The value, as Hot Chocolate gives it.</param>
    /// <exception cref="InvalidOperationException">The descriptor has no setter.</exception>
    /// <exception cref="GraphQLBadRequestException">The value does not fit the property.</exception>
    internal abstract void Set(T item, object? value);

    /// <summary>
    /// Converts a value to <see cref="ValueType"/>, as <see cref="Set"/> and <see cref="Literal"/> do: an enum's
    /// member name becomes the enum, a number the property's numeric type.
    /// </summary>
    /// <param name="value">The value, as Hot Chocolate or <see cref="InputLiterals.Read"/> gives it.</param>
    /// <returns>The value of <see cref="ValueType"/>, boxed.</returns>
    /// <exception cref="GraphQLBadRequestException">The value does not fit the property.</exception>
    internal abstract object? ClrValue(object? value);
}
