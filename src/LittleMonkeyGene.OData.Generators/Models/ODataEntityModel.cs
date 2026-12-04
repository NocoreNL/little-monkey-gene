using LittleMonkeyGene.Generators;

namespace LittleMonkeyGene.OData.Generators;

/// <summary>
/// An entity set of a marked context, as the OData descriptor table describes it.
/// </summary>
/// <param name="SetName">The name of the set property.</param>
/// <param name="Type">The fully qualified name of the entity type.</param>
/// <param name="DisplayName">The name of the entity type, for messages.</param>
/// <param name="NotCreatableBecause">Why <c>new T()</c> cannot be written, or <see langword="null"/> if it can.</param>
/// <param name="Properties">The described properties, base class properties first, each in declaration order.</param>
/// <param name="Navigations">The navigations to other exposed entities.</param>
internal sealed record ODataEntityModel(
    string SetName,
    string Type,
    string DisplayName,
    string? NotCreatableBecause,
    EquatableArray<ODataPropertyModel> Properties,
    EquatableArray<NavigationModel> Navigations);
