namespace LittleMonkeyGene;

/// <summary>
/// One step from a parent entity to a related entity through a navigation.
/// </summary>
/// <param name="ParentType">The entity type that declares the navigation.</param>
/// <param name="Navigation">The name of the navigation property.</param>
public sealed record NavigationHop(Type ParentType, string Navigation);
