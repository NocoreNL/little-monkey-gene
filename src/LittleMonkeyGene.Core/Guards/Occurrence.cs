namespace LittleMonkeyGene;

/// <summary>
/// An entity type at a place in a request: reached from the request root through the navigations of the path.
/// Two occurrences are equal when their entity types and the hops of their paths are.
/// </summary>
/// <param name="EntityType">The entity type that occurs.</param>
/// <param name="Path">The navigations from the request root to the occurrence; empty at the root.</param>
internal sealed record Occurrence(Type EntityType, IReadOnlyList<NavigationHop> Path)
{
    /// <inheritdoc/>
    public bool Equals(Occurrence? other)
        => other is not null && EntityType == other.EntityType && Path.SequenceEqual(other.Path);

    /// <inheritdoc/>
    public override int GetHashCode()
    {
        var hash = default(HashCode);
        hash.Add(EntityType);
        foreach (var hop in Path)
        {
            hash.Add(hop);
        }

        return hash.ToHashCode();
    }
}
