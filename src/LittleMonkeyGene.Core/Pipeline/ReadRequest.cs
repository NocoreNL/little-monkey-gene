namespace LittleMonkeyGene;

/// <summary>
/// A protocol-neutral read: an entity set, optionally followed by one navigation.
/// </summary>
/// <param name="EntitySet">The name of the entity set at the root of the request.</param>
/// <param name="Navigation">The name of a navigation to follow from the root, or <see langword="null"/>.</param>
public sealed record ReadRequest(string EntitySet, string? Navigation = null);
