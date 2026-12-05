using Microsoft.EntityFrameworkCore.Metadata;

namespace LittleMonkeyGene;

/// <summary>
/// What differs between the protocols in the exposed-model pass: which sets, properties and navigations a protocol
/// cannot expose, and the message fragments that name it.
/// </summary>
/// <typeparam name="TProperty">The adapter's property descriptor type.</typeparam>
/// <typeparam name="TNavigation">The adapter's navigation descriptor type.</typeparam>
internal abstract class ExposureRules<TProperty, TNavigation>
    where TProperty : class, IPropertyDescriptor
    where TNavigation : class, INavigationDescriptor
{
    /// <summary>
    /// Gets what a refused key property makes impossible, the end of the exception's message: for example, "the entity
    /// cannot be addressed".
    /// </summary>
    internal abstract string KeyConsequence { get; }

    /// <summary>
    /// Gets what a navigation's target lacks when its type is not exposed, a clause after the target's name: for
    /// example, "which has no entity set".
    /// </summary>
    internal abstract string MissingTarget { get; }

    /// <summary>
    /// Checks a set before anything is built; a set the protocol cannot name throws.
    /// </summary>
    /// <param name="set">The set.</param>
    /// <exception cref="InvalidOperationException">The protocol cannot expose the set at all.</exception>
    internal virtual void CheckSet(IEntitySetDescriptor<TProperty, TNavigation> set)
    {
    }

    /// <summary>
    /// Gives a reason to leave a set out.
    /// </summary>
    /// <param name="set">The set, whose entity type has a key.</param>
    /// <returns>The whole warning, or <see langword="null"/> to keep the set.</returns>
    internal virtual string? RefuseSet(IEntitySetDescriptor<TProperty, TNavigation> set) => null;

    /// <summary>
    /// Gives a reason to leave a property out.
    /// </summary>
    /// <param name="property">The property in the EF Core model.</param>
    /// <param name="descriptor">Its descriptor, whose value type matches the EF Core model.</param>
    /// <returns>
    /// A phrase that follows the property's name and entity type, such as "has type X, which has no EDM type"; or
    /// <see langword="null"/> to keep the property.
    /// </returns>
    internal abstract string? RefuseProperty(IProperty property, TProperty descriptor);

    /// <summary>
    /// Gives a reason to leave a navigation out.
    /// </summary>
    /// <param name="navigation">The navigation in the EF Core model.</param>
    /// <param name="descriptor">Its descriptor, whose target type and shape match the EF Core model.</param>
    /// <returns>
    /// A phrase that follows the navigation's name and entity type, such as "has no setter, so it cannot be
    /// projected"; or <see langword="null"/> to keep the navigation.
    /// </returns>
    internal virtual string? RefuseNavigation(INavigationBase navigation, TNavigation descriptor) => null;
}
