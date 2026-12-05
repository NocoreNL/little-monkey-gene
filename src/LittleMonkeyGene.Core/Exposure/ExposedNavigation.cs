using Microsoft.EntityFrameworkCore.Metadata;

namespace LittleMonkeyGene;

/// <summary>
/// A navigation the exposed-model pass keeps.
/// </summary>
/// <typeparam name="TProperty">The adapter's property descriptor type.</typeparam>
/// <typeparam name="TNavigation">The adapter's navigation descriptor type.</typeparam>
/// <param name="Navigation">The navigation in the EF Core model, a skip navigation included.</param>
/// <param name="Descriptor">Its descriptor.</param>
/// <param name="Target">The exposed entity it leads to.</param>
internal sealed record ExposedNavigation<TProperty, TNavigation>(
    INavigationBase Navigation,
    TNavigation Descriptor,
    ExposedEntity<TProperty, TNavigation> Target)
    where TProperty : class, IPropertyDescriptor
    where TNavigation : class, INavigationDescriptor;
