namespace LittleMonkeyGene;

/// <summary>
/// Limits and defaults of the GraphQL schema of one database context, set with the <c>configure</c> callback of the
/// generated <c>Add{Context}GraphQL</c> registration.
/// </summary>
public sealed class GraphQLApiOptions
{
    /// <summary>
    /// Gets or sets the most navigation hops a selection may make below a root field; a deeper selection is refused
    /// with <c>INVALID_ARGUMENT</c>, naming its path. The default is 3.
    /// </summary>
    public int MaxSelectionDepth { get; set; } = 3;

    /// <summary>
    /// Gets or sets the number of entities a page of a root list field holds when <c>first</c> is not given, and the
    /// largest <c>first</c> accepted; a larger <c>first</c> gets this many. The default is 100; it may not exceed
    /// <see cref="MaxEntitiesPerField"/>.
    /// </summary>
    public int PageSize { get; set; } = 100;

    /// <summary>
    /// Gets or sets the most entities one root field may load, nested lists included; a field that would load more is
    /// answered with <c>INVALID_ARGUMENT</c>. Nested lists are not paged, so this is what bounds them. The default is
    /// 10 000.
    /// </summary>
    public int MaxEntitiesPerField { get; set; } = 10_000;

    /// <summary>
    /// Gets or sets the size Hot Chocolate's cost analysis assumes for a nested list, whose length it cannot know. The
    /// default is 50.
    /// </summary>
    public int AssumedNestedListSize { get; set; } = 50;

    /// <summary>
    /// Gets or sets the deepest <c>where</c> argument accepted, in nested levels of <c>and</c>, <c>or</c>, navigations
    /// and operations; a deeper one is refused with <c>INVALID_ARGUMENT</c>. The default is 32.
    /// </summary>
    public int MaxFilterDepth { get; set; } = 32;

    /// <summary>
    /// Gets or sets the most nodes a <c>where</c> argument may have; a larger one is refused with
    /// <c>INVALID_ARGUMENT</c>. The default is 200.
    /// </summary>
    public int MaxFilterNodes { get; set; } = 200;

    /// <summary>
    /// Gets or sets the most navigations a <c>where</c> argument may follow, counting each reference and each
    /// <c>some</c>, <c>all</c> or <c>none</c> over a collection; a filter with more is refused with
    /// <c>INVALID_ARGUMENT</c>. The default is 16.
    /// </summary>
    /// <remarks>
    /// Every navigation becomes a join or a subquery in SQL, and providers limit those (SQLite to 64 tables in a join).
    /// </remarks>
    public int MaxFilterNavigations { get; set; } = 16;

    /// <summary>
    /// Gets or sets a value indicating whether Hot Chocolate's static cost limits are enforced on the schema. The
    /// default is <see langword="false"/>.
    /// </summary>
    /// <remarks>
    /// Hot Chocolate's cost analysis assumes the worst case for every list, and at the adapter's default sizes it
    /// refuses queries with nested lists that the adapter serves. Unless this is set, the enforced limits are the
    /// adapter's own: <see cref="MaxSelectionDepth"/>, <see cref="MaxEntitiesPerField"/> and the <c>where</c> limits
    /// (<see cref="MaxFilterDepth"/>, <see cref="MaxFilterNodes"/>, <see cref="MaxFilterNavigations"/>). The costs are
    /// still computed, so a client can ask for them.
    /// </remarks>
    public bool EnforceCostLimits { get; set; }

    /// <summary>
    /// Checks that every limit is positive and the page size at most <see cref="MaxEntitiesPerField"/>.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">A limit is zero or negative, or the page size too large.</exception>
    internal void Validate()
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(MaxSelectionDepth);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(PageSize);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(MaxEntitiesPerField);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(PageSize, MaxEntitiesPerField);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(AssumedNestedListSize);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(MaxFilterDepth);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(MaxFilterNodes);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(MaxFilterNavigations);
    }
}
