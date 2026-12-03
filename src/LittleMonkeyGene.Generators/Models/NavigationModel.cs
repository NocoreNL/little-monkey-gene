namespace LittleMonkeyGene.Generators;

/// <summary>
/// A navigation property from one exposed entity to another.
/// </summary>
internal sealed record NavigationModel(string Name, string Target, bool IsCollection);
