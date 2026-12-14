namespace LittleMonkeyGene;

/// <summary>
/// What the exposed-model pass needs of one of Core's entity sets, which each adapter builds from the table with its
/// own protocol: its name, its entity type and the lookup of its member descriptors. It is generic so that the exposed
/// model hands each adapter back its own descriptor types.
/// </summary>
/// <typeparam name="TProperty">The adapter's property descriptor type.</typeparam>
/// <typeparam name="TNavigation">The adapter's navigation descriptor type.</typeparam>
internal interface IEntitySetDescriptor<out TProperty, out TNavigation>
    where TProperty : class, IPropertyDescriptor
    where TNavigation : class, INavigationDescriptor
{
    /// <summary>
    /// Gets the name of the entity set.
    /// </summary>
    string Name { get; }

    /// <summary>
    /// Gets the CLR type of the set's entities.
    /// </summary>
    Type ClrType { get; }

    /// <summary>
    /// Finds the descriptor of a property.
    /// </summary>
    /// <param name="name">The property name, as the EF Core model names it.</param>
    /// <returns>The descriptor, or <see langword="null"/> if the property has none.</returns>
    TProperty? Property(string name);

    /// <summary>
    /// Finds the descriptor of a navigation.
    /// </summary>
    /// <param name="name">The navigation name, as the EF Core model names it.</param>
    /// <returns>The descriptor, or <see langword="null"/> if the navigation has none.</returns>
    TNavigation? Navigation(string name);
}
