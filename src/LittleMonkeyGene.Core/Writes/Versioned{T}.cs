namespace LittleMonkeyGene;

/// <summary>
/// An entity together with the concurrency token it was read with.
/// </summary>
/// <typeparam name="T">The entity type.</typeparam>
/// <param name="Item">The entity.</param>
/// <param name="Token">
/// The values of the entity's concurrency tokens when it was read, or <see langword="null"/> when its type has none.
/// </param>
public sealed record Versioned<T>(T Item, ConcurrencyToken? Token);
