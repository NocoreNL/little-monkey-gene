namespace LittleMonkeyGene.Generators.Tables;

/// <summary>
/// An entity set of a marked context, as a descriptor table describes it.
/// </summary>
/// <param name="SetName">The name of the set property.</param>
/// <param name="TypeFullName">The fully qualified name of the entity type.</param>
/// <param name="NotCreatableBecause">Why <c>new T()</c> cannot be written, or <see langword="null"/> if it can.</param>
/// <param name="Properties">The described properties, base class properties first, each in declaration order.</param>
/// <param name="Navigations">The navigations to other exposed entities.</param>
internal sealed record EntityModel(
    string SetName,
    string TypeFullName,
    string? NotCreatableBecause,
    EquatableArray<PropertyModel> Properties,
    EquatableArray<NavigationModel> Navigations);
