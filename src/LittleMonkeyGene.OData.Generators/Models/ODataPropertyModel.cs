namespace LittleMonkeyGene.OData.Generators;

/// <summary>
/// A property of an entity that gets an OData property descriptor.
/// </summary>
/// <param name="Name">The name of the property.</param>
/// <param name="Type">The fully qualified name of the property type, with its nullable annotation.</param>
/// <param name="CanWrite">Whether the property has a public setter that is not <c>init</c>-only.</param>
internal sealed record ODataPropertyModel(string Name, string Type, bool CanWrite);
