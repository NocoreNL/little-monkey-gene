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
    /// answered with <c>INVALID_ARGUMENT</c> instead of a truncated graph. What a refused field loaded still counts
    /// against <see cref="MaxEntitiesPerRequest"/>. Nested lists are not paged, so this is what bounds them in the
    /// response; the database reads at most one more than this per nested list and parent when
    /// <see cref="LimitNestedCollectionsInDatabase"/> is in effect (by default on the providers of
    /// <see cref="LateralJoinProviders"/>, not on SQLite), and all of them otherwise. The default is 10 000.
    /// </summary>
    public int MaxEntitiesPerField { get; set; } = 10_000;

    /// <summary>
    /// Gets or sets the most entities one request may load across all of the adapter's root fields, aliases and
    /// mutation payloads included. The default is 50 000; it may not be less than <see cref="MaxEntitiesPerField"/>.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Before a field loads it reserves part of the budget: a root list field one more than its page (or what is left,
    /// when less is left), a lookup and a mutation payload's re-read one. A field is refused with
    /// <c>INVALID_ARGUMENT</c> before it loads when nothing is left. After the load the field is charged everything it
    /// loaded, its nested lists and the look-ahead row of a page included, and gives back the rest of its reservation;
    /// a field refused by <see cref="MaxEntitiesPerField"/> is charged what it loaded all the same.
    /// </para>
    /// <para>
    /// What this bounds: the top level of every field is reserved before it loads, but nested lists are only counted
    /// after it. One field may therefore load past the budget (its whole load, which nested lists can make larger than
    /// <see cref="MaxEntitiesPerField"/>); it is then refused (a mutation payload's entity is null, the mutation field is not), the
    /// budget counts as used up, and every later root field of the request is refused before it loads. So a request
    /// loads at most this many entities plus what one field loads; with a context factory, the fields already loading
    /// side by side at that moment may each overrun the same way, so at most this many plus
    /// <see cref="MaxConcurrentOperations"/> fields' loads.
    /// </para>
    /// <para>
    /// The reservation is cautious: a list field holds one more than its page while it loads, so with a small budget,
    /// fields running side by side (with a context factory) can be refused although what they would have loaded fits.
    /// How many run at once is bounded by <see cref="MaxConcurrentOperations"/>, and how many there may be by
    /// <see cref="MaxRootFieldsPerRequest"/>.
    /// </para>
    /// </remarks>
    public int MaxEntitiesPerRequest { get; set; } = 50_000;

    /// <summary>
    /// Gets or sets the most root fields of the adapter one request may have, aliases and mutations included; the
    /// fields beyond it are refused with <c>INVALID_ARGUMENT</c> before they do any work. The host's own fields do not
    /// count. Query root fields run side by side, so which of them are refused depends on the order in which Hot
    /// Chocolate starts them, not on their order in the document. The default is 32.
    /// </summary>
    public int MaxRootFieldsPerRequest { get; set; } = 32;

    /// <summary>
    /// Gets or sets the most operations of the adapter that run at once in one request when an
    /// <c>IDbContextFactory</c> gives each operation its own context (and connection); the others wait. Without a
    /// factory the operations of a request share its context and always run one at a time. The default is 4.
    /// </summary>
    public int MaxConcurrentOperations { get; set; } = 4;

    /// <summary>
    /// Gets or sets a value indicating whether the database limits every nested list of a selection, per parent, to
    /// one more than <see cref="MaxEntitiesPerField"/>, ordered by the element's key, so that it stops reading there; a
    /// field with a nested list that reaches the limit is over the cap and refused with <c>INVALID_ARGUMENT</c>. The
    /// default, <see langword="null"/>, decides by provider: limited when the EF Core provider's name is one of
    /// <see cref="LateralJoinProviders"/> (SQL Server and PostgreSQL by default), loaded in full otherwise, which
    /// includes SQLite, any provider not listed there and a provider whose name is not known.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <see langword="true"/> or <see langword="false"/> takes precedence over <see cref="LateralJoinProviders"/>. A
    /// limit inside a nested list that itself selects a navigation (a reference or another list) needs
    /// <c>CROSS APPLY</c> / <c>OUTER APPLY</c> or <c>LATERAL</c> in SQL. SQL Server and PostgreSQL have them; SQLite does
    /// not, and EF Core refuses such a query on SQLite. Forcing <see langword="true"/> on a provider without them, such
    /// as SQLite, limits in SQL only the selections whose nested lists hold nothing but scalars; others fail with
    /// <c>INTERNAL</c>. <see langword="false"/> never limits in SQL.
    /// </para>
    /// <para>
    /// Loaded in full, as on SQLite or an unlisted provider by default, nested lists are counted afterwards against
    /// <see cref="MaxEntitiesPerField"/> and <see cref="MaxEntitiesPerRequest"/>: the response is bounded, the database
    /// work is not.
    /// </para>
    /// <para>
    /// The limit is per parent, so it multiplies across levels: one nested level can read the page times one more
    /// than <see cref="MaxEntitiesPerField"/> rows (100 × 10 001 at the defaults) before the field is refused.
    /// </para>
    /// <para>
    /// The provider is read once, from the context the schema is built from at startup, and the decision is logged
    /// then (information level).
    /// </para>
    /// </remarks>
    public bool? LimitNestedCollectionsInDatabase { get; set; }

    /// <summary>
    /// Gets the EF Core providers, by their name as <c>DbContext.Database.ProviderName</c> gives it and compared
    /// case-sensitively, known to translate a limit inside a nested list that selects a navigation, with <c>APPLY</c>
    /// or <c>LATERAL</c>. Where <see cref="LimitNestedCollectionsInDatabase"/> is <see langword="null"/>, the default,
    /// nested lists are limited in the database on these providers and loaded in full on every other. The default
    /// holds <c>Microsoft.EntityFrameworkCore.SqlServer</c> and <c>Npgsql.EntityFrameworkCore.PostgreSQL</c>.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Add a provider that translates them, such as <c>options.LateralJoinProviders.Add("Pomelo.EntityFrameworkCore.MySql")</c>
    /// for MySQL 8.0.14 or later, or remove one to have its nested lists loaded in full. An entry must not be
    /// <see langword="null"/> or blank.
    /// </para>
    /// <para>
    /// A provider that is not listed, SQLite among them, loads nested lists in full and counts them afterwards: correct
    /// on every provider, but the database work is not bounded, as <see cref="LimitNestedCollectionsInDatabase"/>
    /// describes. A listed provider that cannot translate them answers <c>INTERNAL</c> for a selection with a
    /// navigation below a nested list. <see cref="LimitNestedCollectionsInDatabase"/>, when set, takes precedence over
    /// this set.
    /// </para>
    /// </remarks>
    public ISet<string> LateralJoinProviders { get; } = new HashSet<string>(StringComparer.Ordinal)
    {
        "Microsoft.EntityFrameworkCore.SqlServer",
        "Npgsql.EntityFrameworkCore.PostgreSQL",
    };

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
    /// Checks that every limit is positive, the page size at most <see cref="MaxEntitiesPerField"/>,
    /// <see cref="MaxEntitiesPerRequest"/> at least <see cref="MaxEntitiesPerField"/>, and no entry of
    /// <see cref="LateralJoinProviders"/> blank.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">
    /// A limit is zero or negative, the page size too large, or the request's cap smaller than a field's.
    /// </exception>
    /// <exception cref="ArgumentException">An entry of <see cref="LateralJoinProviders"/> is <see langword="null"/> or blank.</exception>
    internal void Validate()
    {
        if (LateralJoinProviders.Any(string.IsNullOrWhiteSpace))
        {
            throw new ArgumentException("An entry of GraphQLOptions.LateralJoinProviders is null or blank; name each provider as DbContext.Database.ProviderName gives it.", nameof(LateralJoinProviders));
        }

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
