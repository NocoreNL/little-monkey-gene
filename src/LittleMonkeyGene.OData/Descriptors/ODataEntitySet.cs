using System.Diagnostics.CodeAnalysis;
using System.Linq.Expressions;

namespace LittleMonkeyGene;

/// <summary>
/// An entity set the OData adapter exposes: its name and the typed access to the entity's properties and
/// navigations. The generated code builds one per <c>DbSet</c>; the EF Core model decides which of them are used.
/// </summary>
public abstract class ODataEntitySet : IEntitySetDescriptor<IPropertyDescriptor, INavigationDescriptor>
{
    private protected ODataEntitySet(string name)
    {
        ArgumentException.ThrowIfNullOrEmpty(name);
        Name = name;
    }

    /// <summary>
    /// Gets the name of the entity set, as it appears in URLs.
    /// </summary>
    public string Name { get; }

    /// <summary>
    /// Gets the CLR type of the set's entities.
    /// </summary>
    public abstract Type ClrType { get; }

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
    /// Gives the value type of a property that has a descriptor.
    /// </summary>
    /// <param name="name">The property name.</param>
    /// <param name="valueType">The value type, if the property has a descriptor.</param>
    /// <returns>Whether the property has a descriptor.</returns>
    internal abstract bool TryGetPropertyType(string name, [NotNullWhen(true)] out Type? valueType);

    /// <summary>
    /// Gives the shape of a navigation that has a descriptor.
    /// </summary>
    /// <param name="name">The navigation name.</param>
    /// <param name="targetType">The entity type it leads to, if the navigation has a descriptor.</param>
    /// <param name="isCollection">Whether it leads to a collection.</param>
    /// <returns>Whether the navigation has a descriptor.</returns>
    internal abstract bool TryGetNavigation(string name, [NotNullWhen(true)] out Type? targetType, out bool isCollection);

    /// <summary>
    /// Reads a property, or follows a navigation, that has a descriptor, from an instance expression.
    /// </summary>
    /// <param name="instance">An expression of type <see cref="ClrType"/>.</param>
    /// <param name="member">The name of the property or navigation.</param>
    /// <returns>The access, or <see langword="null"/> if the member has no descriptor.</returns>
    internal abstract Expression? Access(Expression instance, string member);

    /// <summary>
    /// Gives a value for a property as a parameter, converted to the property's type.
    /// </summary>
    /// <param name="property">The name of the property.</param>
    /// <param name="value">The value, as the OData parser gives it.</param>
    /// <returns>A member read on a captured closure, of the property's type.</returns>
    /// <exception cref="ODataTranslationException">The property has no descriptor, or the value does not fit it.</exception>
    internal abstract Expression Literal(string property, object? value);

    /// <summary>
    /// Tests whether a collection navigation of an instance has any element, or any element that matches a predicate.
    /// </summary>
    /// <param name="instance">An expression of type <see cref="ClrType"/>.</param>
    /// <param name="navigation">The name of the collection navigation.</param>
    /// <param name="body">Builds the predicate's body from its parameter, an element; <see langword="null"/> for none.</param>
    /// <returns>A <see cref="bool"/> expression.</returns>
    /// <exception cref="ODataTranslationException">The navigation has no descriptor or leads to a single entity.</exception>
    internal abstract Expression Any(Expression instance, string navigation, Func<ParameterExpression, Expression>? body);

    /// <summary>
    /// Tests whether every element of a collection navigation of an instance matches a predicate.
    /// </summary>
    /// <param name="instance">An expression of type <see cref="ClrType"/>.</param>
    /// <param name="navigation">The name of the collection navigation.</param>
    /// <param name="body">Builds the predicate's body from its parameter, an element.</param>
    /// <returns>A <see cref="bool"/> expression.</returns>
    /// <exception cref="ODataTranslationException">The navigation has no descriptor or leads to a single entity.</exception>
    internal abstract Expression All(Expression instance, string navigation, Func<ParameterExpression, Expression> body);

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
    /// <exception cref="ODataTranslationException">The property has no descriptor.</exception>
    internal abstract ApiQuery<TRoot> Order<TRoot>(ApiQuery<TRoot> query, LambdaExpression path, string property, bool descending, bool then)
        where TRoot : class;

    /// <summary>
    /// Calls the visitor with this set at its entity type.
    /// </summary>
    /// <param name="visitor">The visitor.</param>
    /// <returns>The visitor's task.</returns>
    internal abstract Task AcceptAsync(IODataSetVisitor visitor);
}
