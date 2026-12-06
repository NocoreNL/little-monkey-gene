using System.Linq.Expressions;

namespace LittleMonkeyGene;

/// <summary>
/// An entity set the OData adapter exposes: its name and the typed access to the entity's properties and
/// navigations. <see cref="ODataDescriptorBuilder"/> builds one per set of the context's entity table; the EF Core
/// model decides which of them are used.
/// </summary>
internal abstract class ODataEntitySet : IEntitySetDescriptor<IPropertyDescriptor, INavigationDescriptor>
{
    private protected ODataEntitySet(string name)
    {
        ArgumentException.ThrowIfNullOrEmpty(name);
        Name = name;
    }

    /// <inheritdoc/>
    string IEntitySetDescriptor<IPropertyDescriptor, INavigationDescriptor>.Name => Name;

    /// <inheritdoc/>
    Type IEntitySetDescriptor<IPropertyDescriptor, INavigationDescriptor>.ClrType => ClrType;

    /// <summary>
    /// Gets the name of the entity set, as it appears in URLs.
    /// </summary>
    internal string Name { get; }

    /// <summary>
    /// Gets the CLR type of the set's entities.
    /// </summary>
    internal abstract Type ClrType { get; }

    /// <inheritdoc/>
    IPropertyDescriptor? IEntitySetDescriptor<IPropertyDescriptor, INavigationDescriptor>.Property(string name) => Property(name);

    /// <inheritdoc/>
    INavigationDescriptor? IEntitySetDescriptor<IPropertyDescriptor, INavigationDescriptor>.Navigation(string name) => Navigation(name);

    /// <summary>
    /// Finds the descriptor of a property, seen without the entity type.
    /// </summary>
    /// <param name="name">The property name.</param>
    /// <returns>The descriptor, or <see langword="null"/> if the property has none.</returns>
    internal abstract IPropertyDescriptor? Property(string name);

    /// <summary>
    /// Finds the descriptor of a navigation, seen without the entity types.
    /// </summary>
    /// <param name="name">The navigation name.</param>
    /// <returns>The descriptor, or <see langword="null"/> if the navigation has none.</returns>
    internal abstract INavigationDescriptor? Navigation(string name);

    /// <summary>
    /// Adds an ordering on a property of this set's entity type to a query of <typeparamref name="TRoot"/>.
    /// </summary>
    /// <typeparam name="TRoot">The entity type of the query.</typeparam>
    /// <param name="query">The query.</param>
    /// <param name="path">Leads from <typeparamref name="TRoot"/> to this set's entity type: the identity, or a single-valued navigation.</param>
    /// <param name="property">The name of the property.</param>
    /// <param name="descending">Whether the ordering is descending.</param>
    /// <param name="then">Whether the ordering follows another one.</param>
    /// <returns>The ordered query.</returns>
    /// <exception cref="ODataRequestException">The property has no descriptor.</exception>
    internal abstract ApiQuery<TRoot> Order<TRoot>(ApiQuery<TRoot> query, LambdaExpression path, string property, bool descending, bool then)
        where TRoot : class;

    /// <summary>
    /// Makes the ordering key for a property of this set's entity type, for a query of <typeparamref name="TRoot"/>.
    /// </summary>
    /// <typeparam name="TRoot">The entity type that is ordered.</typeparam>
    /// <param name="path">Leads from <typeparamref name="TRoot"/> to this set's entity type: the identity, or a single-valued navigation.</param>
    /// <param name="property">The name of the property.</param>
    /// <param name="descending">Whether the ordering is descending.</param>
    /// <returns>The key.</returns>
    /// <exception cref="ODataRequestException">The property has no descriptor.</exception>
    internal abstract NavigationOrdering OrderingKey<TRoot>(LambdaExpression path, string property, bool descending)
        where TRoot : class;

    /// <summary>
    /// Reads a navigation of an entity of this set: the related entity or <see langword="null"/> for a reference, the
    /// sequence of related entities for a collection.
    /// </summary>
    /// <param name="item">An entity of this set's entity type.</param>
    /// <param name="navigation">The name of the navigation.</param>
    /// <returns>The navigation's value.</returns>
    /// <exception cref="InvalidOperationException">The navigation has no descriptor.</exception>
    internal abstract object? NavigationValue(object item, string navigation);

    /// <summary>
    /// Calls the visitor with this set at its entity type.
    /// </summary>
    /// <param name="visitor">The visitor.</param>
    /// <returns>The visitor's task.</returns>
    internal abstract Task AcceptAsync(IODataSetVisitor visitor);

    /// <summary>
    /// Calls the visitor with this set at its entity type and gives its result.
    /// </summary>
    /// <typeparam name="TResult">The type of the visitor's result.</typeparam>
    /// <param name="visitor">The visitor.</param>
    /// <returns>The visitor's result.</returns>
    internal abstract TResult Accept<TResult>(IODataSetVisitor<TResult> visitor);
}
