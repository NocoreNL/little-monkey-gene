using System.Linq.Expressions;

namespace LittleMonkeyGene;

/// <summary>
/// A scalar or owned-reference property of an entity type the OData adapter exposes.
/// </summary>
/// <typeparam name="T">The type that declares the property.</typeparam>
internal abstract class ODataProperty<T> : IPropertyDescriptor
    where T : class
{
    private protected ODataProperty(string name)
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

    /// <summary>
    /// Gets the name of the property.
    /// </summary>
    internal string Name { get; }

    /// <summary>
    /// Gets the CLR type of the property's value.
    /// </summary>
    internal abstract Type ValueType { get; }

    /// <summary>
    /// Gets a value indicating whether the property's CLR type is a value type, which has no null.
    /// </summary>
    internal abstract bool IsValueType { get; }

    /// <summary>
    /// Gets <see langword="default"/> of the property's CLR type, boxed: what a <c>PUT</c> gives a value-type property
    /// its body leaves out.
    /// </summary>
    internal abstract object? DefaultValue { get; }

    /// <summary>
    /// Gets a value indicating whether the property has a setter.
    /// </summary>
    internal abstract bool CanWrite { get; }

    /// <summary>
    /// Gets the property read as an expression, such as <c>p =&gt; p.Price</c>.
    /// </summary>
    internal abstract LambdaExpression Template { get; }

    /// <summary>
    /// Gets a value indicating whether a projection can set the property: its template reads a property with a setter
    /// on the template's own parameter.
    /// </summary>
    internal abstract bool CanProject { get; }

    /// <inheritdoc/>
    Expression IPropertyDescriptor.Access(Expression instance) => Access(instance);

    /// <inheritdoc/>
    Expression IPropertyDescriptor.Literal(object? value) => Literal(value);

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
    /// <param name="value">The value, as the OData parser gives it.</param>
    /// <returns>An expression of type <see cref="ValueType"/>.</returns>
    /// <exception cref="ODataRequestException">The value does not fit the property.</exception>
    internal abstract Expression Literal(object? value);

    /// <summary>
    /// Converts a value to <see cref="ValueType"/>, as a key part is handed to the core.
    /// </summary>
    /// <param name="value">The value, as the OData parser gives it.</param>
    /// <returns>The value of <see cref="ValueType"/>, boxed.</returns>
    /// <exception cref="ODataRequestException">The value does not fit the property.</exception>
    internal abstract object? ClrValue(object? value);

    /// <summary>
    /// Orders a query by this property, read from the entity a path leads to.
    /// </summary>
    /// <typeparam name="TRoot">The entity type of the query.</typeparam>
    /// <param name="query">The query.</param>
    /// <param name="path">A lambda from <typeparamref name="TRoot"/> to <typeparamref name="T"/>, or the identity.</param>
    /// <param name="descending">Whether to order descending.</param>
    /// <param name="then">Whether to add to an earlier ordering rather than replace it.</param>
    /// <returns>The ordered query.</returns>
    /// <exception cref="ArgumentException"><paramref name="path"/> does not lead from <typeparamref name="TRoot"/> to <typeparamref name="T"/>.</exception>
    internal abstract ApiQuery<TRoot> Order<TRoot>(ApiQuery<TRoot> query, LambdaExpression path, bool descending, bool then)
        where TRoot : class;

    /// <summary>
    /// Makes the ordering key for this property, read from the entity a path leads to, for an ordering that Core guards.
    /// </summary>
    /// <typeparam name="TRoot">The entity type that is ordered.</typeparam>
    /// <param name="path">A lambda from <typeparamref name="TRoot"/> to <typeparamref name="T"/>, or the identity.</param>
    /// <param name="descending">Whether to order descending.</param>
    /// <returns>The key.</returns>
    /// <exception cref="ArgumentException"><paramref name="path"/> does not lead from <typeparamref name="TRoot"/> to <typeparamref name="T"/>.</exception>
    internal abstract NavigationOrdering OrderingKey<TRoot>(LambdaExpression path, bool descending)
        where TRoot : class;

    /// <summary>
    /// Reads the property's value from an item.
    /// </summary>
    /// <param name="item">The item.</param>
    /// <returns>The value, boxed.</returns>
    internal abstract object? Get(T item);

    /// <summary>
    /// Reads the property's value from an item seen without its type.
    /// </summary>
    /// <param name="item">The item, of type <typeparamref name="T"/>.</param>
    /// <returns>The value, boxed.</returns>
    internal object? GetBoxed(object item) => Get((T)item);

    /// <summary>
    /// Writes a value, converted to <see cref="ValueType"/>, to an item.
    /// </summary>
    /// <param name="item">The item.</param>
    /// <param name="value">The value, as the OData reader gives it.</param>
    /// <exception cref="InvalidOperationException">The property has no setter.</exception>
    /// <exception cref="ODataRequestException">The value does not fit the property.</exception>
    internal abstract void Set(T item, object? value);
}
