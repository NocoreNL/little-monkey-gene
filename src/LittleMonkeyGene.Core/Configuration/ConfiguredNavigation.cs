namespace LittleMonkeyGene;

/// <summary>
/// A navigation named in the API configuration.
/// </summary>
/// <param name="ParentType">The entity type the navigation was named on.</param>
/// <param name="Name">The name of the navigation property.</param>
internal readonly record struct ConfiguredNavigation(Type ParentType, string Name);
