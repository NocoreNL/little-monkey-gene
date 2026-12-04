namespace LittleMonkeyGene.Generators.Tables;

/// <summary>
/// A property of an entity that gets a descriptor.
/// </summary>
/// <param name="Name">The name of the property.</param>
/// <param name="TypeFullName">The fully qualified name of the property type, with its nullable annotation.</param>
/// <param name="CanWrite">Whether the property has a public setter that is not <c>init</c>-only.</param>
internal sealed record PropertyModel(string Name, string TypeFullName, bool CanWrite);
