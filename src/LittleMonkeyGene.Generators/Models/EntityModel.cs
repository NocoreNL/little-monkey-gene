namespace LittleMonkeyGene.Generators;

/// <summary>
/// An entity exposed through a set of a marked context: what the hook table registers for it and what the entity table
/// describes of it.
/// </summary>
/// <param name="SetName">The name of the set property.</param>
/// <param name="Type">The fully qualified name of the entity type.</param>
/// <param name="BaseTypes">The fully qualified names of the entity's base classes and interfaces.</param>
/// <param name="Navigations">The navigations to other exposed entities.</param>
/// <param name="NotCreatableBecause">Why <c>new T()</c> cannot be written, or <see langword="null"/> if it can.</param>
/// <param name="Properties">The described properties, base class properties first, each in declaration order.</param>
internal sealed record EntityModel(
    string SetName,
    string Type,
    EquatableArray<string> BaseTypes,
    EquatableArray<NavigationModel> Navigations,
    string? NotCreatableBecause,
    EquatableArray<PropertyModel> Properties);
