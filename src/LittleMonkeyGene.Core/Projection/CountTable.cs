using System.Runtime.CompilerServices;

namespace LittleMonkeyGene;

/// <summary>
/// The number of elements a projection counted in a nested collection beside the entity that owns it, keyed by the
/// entity object itself, so that an adapter can give the count wherever the entity sits in the result. The entries
/// live as long as their entity and need no cleanup; the table is safe for many requests at once.
/// </summary>
internal static class CountTable
{
    private static readonly ConditionalWeakTable<object, Dictionary<string, int>> Counts = [];

    /// <summary>
    /// Attaches the count of one navigation to an entity, replacing any it held for that navigation. A projection
    /// calls this on the client for every entity whose selection counts a navigation.
    /// </summary>
    /// <param name="entity">The entity the projection built.</param>
    /// <param name="navigation">The name of the counted navigation.</param>
    /// <param name="count">The number of elements the navigation's filters accept, ignoring skip and take.</param>
    /// <returns><paramref name="entity"/>.</returns>
    internal static object Attach(object entity, string navigation, int count)
    {
        ArgumentNullException.ThrowIfNull(entity);
        ArgumentNullException.ThrowIfNull(navigation);
        var counts = Counts.GetOrCreateValue(entity);
        lock (counts)
        {
            counts[navigation] = count;
        }

        return entity;
    }

    /// <summary>
    /// Finds the count attached to an entity for a navigation.
    /// </summary>
    /// <param name="entity">The entity.</param>
    /// <param name="navigation">The name of the navigation.</param>
    /// <returns>The count, or <see langword="null"/> when no count was asked for.</returns>
    internal static int? Find(object entity, string navigation)
    {
        ArgumentNullException.ThrowIfNull(entity);
        ArgumentNullException.ThrowIfNull(navigation);
        if (!Counts.TryGetValue(entity, out var counts))
        {
            return null;
        }

        lock (counts)
        {
            return counts.TryGetValue(navigation, out var count) ? count : null;
        }
    }
}
