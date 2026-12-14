using System.Linq.Expressions;

namespace LittleMonkeyGene;

/// <summary>
/// A scalar or owned-reference property of an entity type both adapters expose, seen without its entity type: its
/// shape, its template for projections, its values as expressions and as CLR values, and its orderings.
/// <see cref="EntitySets"/> builds one per property entry, with the protocol of the adapter it is built for.
/// </summary>
internal abstract class EntityProperty : IPropertyDescriptor
{
    private protected EntityProperty(string name)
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
    /// Gets the name of the property, as the EF Core model names it.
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
    /// Gets <see langword="default"/> of the property's CLR type, boxed: what a replacement gives a value-type property
    /// its body leaves out.
    /// </summary>
    internal abstract object? DefaultValue { get; }

    /// <summary>
    /// Gets a value indicating whether the property has a setter the descriptor can call, which inserts need.
    /// </summary>
    internal abstract bool CanWrite { get; }

    /// <summary>
    /// Gets the property read as an expression, such as <c>p =&gt; p.Price</c>, which projections bind.
    /// </summary>
    internal abstract LambdaExpression Template { get; }

    /// <summary>
    /// Gets a value indicating whether a projection can set the property: <see cref="Template"/> reads a property with
    /// a setter on the template's own parameter, as <see cref="EntitySelection"/> requires of a member.
    /// </summary>
    internal abstract bool CanProject { get; }

    /// <inheritdoc/>
    Expression IPropertyDescriptor.Access(Expression instance) => Access(instance);

    /// <inheritdoc/>
    Expression IPropertyDescriptor.Literal(object? value) => Literal(value);

    /// <summary>
    /// Reads the property from an instance expression, by the template's body with its parameter replaced.
    /// </summary>
    /// <param name="instance">An expression of the entity type.</param>
    /// <returns>An expression of type <see cref="ValueType"/>.</returns>
    internal abstract Expression Access(Expression instance);

    /// <summary>
    /// Gives a value, converted to <see cref="ValueType"/>, as an expression that Entity Framework Core turns into a
    /// SQL parameter: a member read on a captured closure, never a constant.
    /// </summary>
    /// <param name="value">The value, as the adapter's parser gives it.</param>
    /// <returns>An expression of type <see cref="ValueType"/>.</returns>
    /// <remarks>A value that does not fit throws the protocol's <see cref="AdapterProtocol.BadValue"/>.</remarks>
    internal abstract Expression Literal(object? value);

    /// <summary>
    /// Converts a value to <see cref="ValueType"/>, as a key part or a change is handed to the core.
    /// </summary>
    /// <param name="value">The value, as the adapter's parser or reader gives it.</param>
    /// <returns>The value of <see cref="ValueType"/>, boxed.</returns>
    /// <remarks>A value that does not fit throws the protocol's <see cref="AdapterProtocol.BadValue"/>.</remarks>
    internal abstract object? ClrValue(object? value);

    /// <summary>
    /// Reads the property's value from an entity seen without its type.
    /// </summary>
    /// <param name="item">The entity, of the descriptor's entity type.</param>
    /// <returns>The value, boxed.</returns>
    internal abstract object? GetValue(object item);

    /// <summary>
    /// Orders a query by this property, read from the entity a path leads to. Core's guarded ordering orders a
    /// property the EF Core model allows to be null by its null rank first.
    /// </summary>
    /// <typeparam name="TRoot">The entity type of the query.</typeparam>
    /// <param name="query">The query.</param>
    /// <param name="path">
    /// A lambda from <typeparamref name="TRoot"/> to the descriptor's entity type: the identity
    /// (<see cref="EntitySet{T}.Identity"/>), or a single-valued navigation.
    /// </param>
    /// <param name="descending">Whether to order descending.</param>
    /// <param name="then">Whether to add to an earlier ordering rather than replace it.</param>
    /// <returns>The ordered query.</returns>
    /// <exception cref="ArgumentException"><paramref name="path"/> does not lead from <typeparamref name="TRoot"/> to the descriptor's entity type.</exception>
    internal abstract ApiQuery<TRoot> Order<TRoot>(ApiQuery<TRoot> query, LambdaExpression path, bool descending, bool then)
        where TRoot : class;

    /// <summary>
    /// Makes the ordering key for this property, read from the entity a path leads to, for an ordering that Core guards.
    /// </summary>
    /// <typeparam name="TRoot">The entity type that is ordered.</typeparam>
    /// <param name="path">
    /// A lambda from <typeparamref name="TRoot"/> to the descriptor's entity type: the identity
    /// (<see cref="EntitySet{T}.Identity"/>), or a single-valued navigation.
    /// </param>
    /// <param name="descending">Whether to order descending.</param>
    /// <returns>The key.</returns>
    /// <exception cref="ArgumentException"><paramref name="path"/> does not lead from <typeparamref name="TRoot"/> to the descriptor's entity type.</exception>
    internal abstract NavigationOrdering OrderingKey<TRoot>(LambdaExpression path, bool descending)
        where TRoot : class;
}
