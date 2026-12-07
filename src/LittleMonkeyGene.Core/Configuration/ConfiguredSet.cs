namespace LittleMonkeyGene;

/// <summary>
/// An entity set named in the API configuration.
/// </summary>
/// <param name="Name">The name of the set: the name of the context's <c>DbSet</c> property.</param>
/// <param name="EntityType">The entity type of the set.</param>
internal readonly record struct ConfiguredSet(string Name, Type EntityType);
