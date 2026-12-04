namespace LittleMonkeyGene;

/// <summary>
/// A page of a root list field, the runtime value of its connection type and of the connection's <c>PageInfo</c>.
/// </summary>
/// <param name="Nodes">The entities of the page.</param>
/// <param name="HasNextPage">Whether more entities follow the page.</param>
internal sealed record ConnectionPage(IReadOnlyList<object> Nodes, bool HasNextPage)
{
    /// <summary>
    /// Gets the edges of the page, one per entity.
    /// </summary>
    internal IReadOnlyList<Edge> Edges => [.. Nodes.Select(n => new Edge(n))];

    /// <summary>
    /// An edge of a connection, the runtime value of its edge type.
    /// </summary>
    /// <param name="Node">The entity.</param>
    internal sealed record Edge(object Node);
}
