using Microsoft.EntityFrameworkCore.Metadata;

namespace LittleMonkeyGene;

/// <summary>
/// An entity set the exposed-model pass keeps, with its EF Core entity type and the members it exposes.
/// </summary>
/// <typeparam name="TProperty">The adapter's property descriptor type.</typeparam>
/// <typeparam name="TNavigation">The adapter's navigation descriptor type.</typeparam>
internal sealed class ExposedEntity<TProperty, TNavigation>
    where TProperty : class, IPropertyDescriptor
    where TNavigation : class, INavigationDescriptor
{
    private readonly Dictionary<string, TProperty> _properties;
    private Dictionary<string, TNavigation> _navigations = new(StringComparer.Ordinal);

    /// <summary>
    /// Initializes a new instance of the <see cref="ExposedEntity{TProperty, TNavigation}"/> class, without
    /// navigations; <see cref="SetNavigations"/> adds them once every entity exists.
    /// </summary>
    /// <param name="set">The set.</param>
    /// <param name="entityType">The set's entity type in the EF Core model.</param>
    /// <param name="properties">The exposed properties, in the order of the EF Core model.</param>
    /// <param name="keys">The exposed key properties, in the order of the primary key.</param>
    internal ExposedEntity(
        IEntitySetDescriptor<TProperty, TNavigation> set,
        IEntityType entityType,
        IReadOnlyList<ExposedProperty<TProperty>> properties,
        IReadOnlyList<ExposedProperty<TProperty>> keys)
    {
        Set = set;
        EntityType = entityType;
        Properties = properties;
        Keys = keys;
        _properties = properties.ToDictionary(p => p.Property.Name, p => p.Descriptor, StringComparer.Ordinal);
    }

    /// <summary>
    /// Gets the set.
    /// </summary>
    internal IEntitySetDescriptor<TProperty, TNavigation> Set { get; }

    /// <summary>
    /// Gets the set's entity type in the EF Core model.
    /// </summary>
    internal IEntityType EntityType { get; }

    /// <summary>
    /// Gets or sets a value indicating whether the API configuration makes the set nested-only: its entities are
    /// reached through navigations only, never at the top level.
    /// </summary>
    internal bool NestedOnly { get; set; }

    /// <summary>
    /// Gets the exposed properties, in the order of the EF Core model; the discriminator is never one of them.
    /// </summary>
    internal IReadOnlyList<ExposedProperty<TProperty>> Properties { get; }

    /// <summary>
    /// Gets the key properties, in the order of the primary key; every one of them is exposed.
    /// </summary>
    internal IReadOnlyList<ExposedProperty<TProperty>> Keys { get; }

    /// <summary>
    /// Gets the exposed navigations, in the order of the EF Core model, skip navigations last.
    /// </summary>
    internal IReadOnlyList<ExposedNavigation<TProperty, TNavigation>> Navigations { get; private set; } = [];

    /// <summary>
    /// Finds the descriptor of an exposed property.
    /// </summary>
    /// <param name="name">The property name.</param>
    /// <returns>The descriptor, or <see langword="null"/> if the property is not exposed.</returns>
    internal TProperty? Property(string name) => _properties.GetValueOrDefault(name);

    /// <summary>
    /// Finds the descriptor of an exposed navigation.
    /// </summary>
    /// <param name="name">The navigation name.</param>
    /// <returns>The descriptor, or <see langword="null"/> if the navigation is not exposed.</returns>
    internal TNavigation? Navigation(string name) => _navigations.GetValueOrDefault(name);

    /// <summary>
    /// Sets the exposed navigations, which can lead to any exposed entity and so come after every entity exists.
    /// </summary>
    /// <param name="navigations">The navigations.</param>
    internal void SetNavigations(IReadOnlyList<ExposedNavigation<TProperty, TNavigation>> navigations)
    {
        Navigations = navigations;
        _navigations = navigations.ToDictionary(n => n.Navigation.Name, n => n.Descriptor, StringComparer.Ordinal);
    }
}
