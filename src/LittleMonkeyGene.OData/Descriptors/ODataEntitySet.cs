using System.Diagnostics.CodeAnalysis;

namespace LittleMonkeyGene;

/// <summary>
/// An entity set the OData adapter exposes: its name and the typed access to the entity's properties and
/// navigations. The generated code builds one per <c>DbSet</c>; the EF Core model decides which of them are used.
/// </summary>
public abstract class ODataEntitySet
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
}
