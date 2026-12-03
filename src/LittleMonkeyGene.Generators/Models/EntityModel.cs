namespace LittleMonkeyGene.Generators;

/// <summary>
/// An entity exposed through a set of a marked context.
/// </summary>
/// <param name="SetName">The name of the set property.</param>
/// <param name="Type">The fully qualified name of the entity type.</param>
/// <param name="BaseTypes">The fully qualified names of the entity's base classes and interfaces.</param>
/// <param name="Navigations">The navigations to other exposed entities.</param>
internal sealed record EntityModel(
    string SetName,
    string Type,
    EquatableArray<string> BaseTypes,
    EquatableArray<NavigationModel> Navigations);
