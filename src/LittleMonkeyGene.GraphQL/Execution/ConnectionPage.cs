namespace LittleMonkeyGene;

/// <summary>
/// A page of a root list field, the runtime value of its connection type and of the connection's <c>PageInfo</c>.
/// </summary>
/// <param name="nodes">The entities of the page.</param>
/// <param name="hasNextPage">Whether more entities follow the page.</param>
/// <param name="cursorOf">Writes the cursor of an entity of the page.</param>
/// <param name="totalCount">How many entities all pages have together, when it was asked for.</param>
internal sealed class ConnectionPage(IReadOnlyList<object> nodes, bool hasNextPage, Func<object, string> cursorOf, int? totalCount)
{
    private IReadOnlyList<Edge>? _edges;

    /// <summary>
    /// Gets the entities of the page.
    /// </summary>
    internal IReadOnlyList<object> Nodes { get; } = nodes;

    /// <summary>
    /// Gets a value indicating whether more entities follow the page.
    /// </summary>
    internal bool HasNextPage { get; } = hasNextPage;

    /// <summary>
    /// Gets how many entities all pages have together, or <see langword="null"/> when the field did not select it.
    /// </summary>
    internal int? TotalCount { get; } = totalCount;

    /// <summary>
    /// Gets the edges of the page, one per entity, made once.
    /// </summary>
    internal IReadOnlyList<Edge> Edges => _edges ??= [.. Nodes.Select(n => new Edge(n, cursorOf))];

    /// <summary>
    /// Gets the cursor of the first entity, or <see langword="null"/> when the page is empty.
    /// </summary>
    internal string? StartCursor => Nodes.Count == 0 ? null : Edges[0].Cursor;

    /// <summary>
    /// Gets the cursor of the last entity, after which the next page starts, or <see langword="null"/> when the page is
    /// empty.
    /// </summary>
    internal string? EndCursor => Nodes.Count == 0 ? null : Edges[^1].Cursor;

    /// <summary>
    /// An edge of a connection, the runtime value of its edge type.
    /// </summary>
    /// <param name="node">The entity.</param>
    /// <param name="cursorOf">Writes the cursor of the entity.</param>
    internal sealed class Edge(object node, Func<object, string> cursorOf)
    {
        private string? _cursor;

        /// <summary>
        /// Gets the entity.
        /// </summary>
        internal object Node { get; } = node;

        /// <summary>
        /// Gets the cursor of the entity, written when first read.
        /// </summary>
        internal string Cursor => _cursor ??= cursorOf(Node);
    }
}
