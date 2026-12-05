using System.Runtime.CompilerServices;

namespace LittleMonkeyGene;

/// <summary>
/// The concurrency-token values a projection read beside each entity it built, keyed by the entity object itself, so
/// that an adapter can give each entity's token wherever the entity sits in the result. The entries live as long as
/// their entity and need no cleanup; the table is safe for many requests at once.
/// </summary>
internal static class TokenTable
{
    private static readonly ConditionalWeakTable<object, TokenValues?> Values = [];

    /// <summary>
    /// Attaches the token values read for an entity to it, replacing any it held. A projection calls this on the
    /// client for every entity whose selection reads tokens.
    /// </summary>
    /// <param name="entity">The entity the projection built.</param>
    /// <param name="tokens">The values of its concurrency tokens, in model order.</param>
    /// <returns><paramref name="entity"/>.</returns>
    internal static object Attach(object entity, TokenValues? tokens)
    {
        ArgumentNullException.ThrowIfNull(entity);

        // AddOrUpdate, never Add: Add throws on a key the table holds.
        Values.AddOrUpdate(entity, tokens);
        return entity;
    }

    /// <summary>
    /// Finds the token attached to an entity.
    /// </summary>
    /// <param name="entity">The entity.</param>
    /// <returns>The token, or <see langword="null"/> when no token values were attached to the entity.</returns>
    internal static ConcurrencyToken? Find(object entity)
    {
        ArgumentNullException.ThrowIfNull(entity);
        return Values.TryGetValue(entity, out var values) && values is not null
            ? ConcurrencyToken.From(values.ToList())
            : null;
    }
}
