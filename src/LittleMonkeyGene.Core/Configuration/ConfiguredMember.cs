namespace LittleMonkeyGene;

/// <summary>
/// A member named in the API configuration: a navigation or a scalar property.
/// </summary>
/// <param name="ParentType">The entity type the member was named on.</param>
/// <param name="Name">The name of the property.</param>
internal readonly record struct ConfiguredMember(Type ParentType, string Name);
