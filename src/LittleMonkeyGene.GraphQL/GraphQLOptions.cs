namespace LittleMonkeyGene;

/// <summary>
/// Limits and defaults of the GraphQL schema of one database context, set with the <c>configure</c> callback of the
/// generated <c>Add{Context}GraphQL</c> registration.
/// </summary>
public sealed class GraphQLOptions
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
    /// Gets or sets the most entities one root field may answer, nested lists included. The cap applies to the
    /// response after the load: the field's entities are loaded first, then counted, and a field that loaded more is
    /// answered with <c>INVALID_ARGUMENT</c> instead of a truncated graph. Nested lists are not paged, so this is what
    /// bounds them in the response; it does not bound what the database reads. The default is 10 000.
    /// </summary>
    public int MaxEntitiesPerField { get; set; } = 10_000;

    /// <summary>
    /// Gets or sets the most entities one request may answer across all of the adapter's root fields, aliases and
    /// mutation payloads included. The budget is reserved before a field loads: a root list field reserves one more
    /// than its page (or what is left, when less is left), a lookup and a mutation payload's re-read reserve one, and
    /// a field is refused with <c>INVALID_ARGUMENT</c> before it loads when nothing is left. After the load the field
    /// is charged what it answered, its nested lists included, and gives back the rest of its reservation; when that
    /// does not fit what is left, the field is refused after its load (a mutation payload's entity is then null, the
    /// mutation field is not). Root fields that run side by side therefore cannot all load past the budget; how many
    /// run at once is bounded by <see cref="MaxConcurrentOperations"/>, and how many there may be by
    /// <see cref="MaxRootFieldsPerRequest"/>. The default is 50 000; it may not be less than
    /// <see cref="MaxEntitiesPerField"/>.
    /// </summary>
    public int MaxEntitiesPerRequest { get; set; } = 50_000;

    /// <summary>
    /// Gets or sets the most root fields of the adapter one request may have, aliases and mutations included; the
    /// fields beyond it are refused with <c>INVALID_ARGUMENT</c> before they do any work. The host's own fields do not
    /// count. The default is 32.
    /// </summary>
    public int MaxRootFieldsPerRequest { get; set; } = 32;

    /// <summary>
    /// Gets or sets the most operations of the adapter that run at once in one request when an
    /// <c>IDbContextFactory</c> gives each operation its own context (and connection); the others wait. Without a
    /// factory the operations of a request share its context and always run one at a time. The default is 4.
    /// </summary>
    public int MaxConcurrentOperations { get; set; } = 4;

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
    /// adapter's own: <see cref="MaxSelectionDepth"/>, <see cref="MaxEntitiesPerField"/>,
    /// <see cref="MaxEntitiesPerRequest"/>, <see cref="MaxRootFieldsPerRequest"/>, <see cref="MaxConcurrentOperations"/> and
    /// the <c>where</c> limits
    /// (<see cref="MaxFilterDepth"/>, <see cref="MaxFilterNodes"/>, <see cref="MaxFilterNavigations"/>). The costs are
    /// still computed, so a client can ask for them.
    /// </remarks>
    public bool EnforceCostLimits { get; set; }

    /// <summary>
    /// Checks that every limit is positive, the page size at most <see cref="MaxEntitiesPerField"/>, and
    /// <see cref="MaxEntitiesPerRequest"/> at least <see cref="MaxEntitiesPerField"/>.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">
    /// A limit is zero or negative, the page size too large, or the request's cap smaller than a field's.
    /// </exception>
    internal void Validate()
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(MaxSelectionDepth);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(PageSize);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(MaxEntitiesPerField);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(PageSize, MaxEntitiesPerField);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(MaxEntitiesPerRequest);
        ArgumentOutOfRangeException.ThrowIfLessThan(MaxEntitiesPerRequest, MaxEntitiesPerField);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(MaxRootFieldsPerRequest);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(MaxConcurrentOperations);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(AssumedNestedListSize);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(MaxFilterDepth);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(MaxFilterNodes);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(MaxFilterNavigations);
    }
}
