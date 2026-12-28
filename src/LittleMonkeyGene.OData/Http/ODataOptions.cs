using System.Text.RegularExpressions;
using Microsoft.OpenApi;

namespace LittleMonkeyGene;

/// <summary>
/// Limits and defaults of one OData endpoint, set with the <c>configure</c> callback of
/// <see cref="ODataEndpointRouteBuilderExtensions.MapOData{TContext}"/>.
/// </summary>
public sealed partial class ODataOptions
{
    /// <summary>
    /// The largest <see cref="PageSize"/> that is accepted.
    /// </summary>
    public const int MaxPageSize = 10_000;

    /// <summary>
    /// Gets or sets the most entities one response holds; a larger result gets a next link. The default is 100, the
    /// largest accepted value <see cref="MaxPageSize"/>.
    /// </summary>
    public int PageSize { get; set; } = 100;

    /// <summary>
    /// Gets or sets the longest request URL, path and query, in characters; a longer one is refused with <c>400</c>.
    /// The default is 4096.
    /// </summary>
    /// <remarks>
    /// The next links of expanded collections are held to it too, so that each can be followed: a request whose
    /// nested next link would be longer is refused with <c>400</c>.
    /// </remarks>
    public int MaxUrlLength { get; set; } = 4096;

    /// <summary>
    /// Gets or sets the deepest <c>$filter</c> expression accepted, in levels of operator nesting: each operator,
    /// function call, lambda, <c>not</c> and unary minus counts one level, and a chain of operators of one precedence
    /// written without parentheses, such as <c>a and b and c</c>, is as deep as <c>a and b</c>; parentheses do not
    /// count. The same measure applies to filters nested in <c>$expand</c>. A deeper one is refused with <c>400</c>.
    /// The default is 32.
    /// </summary>
    /// <remarks>
    /// ODataLib refuses an expression more than about 99 parentheses deep on its own.
    /// </remarks>
    public int MaxFilterDepth { get; set; } = 32;

    /// <summary>
    /// Gets or sets the most nodes a <c>$filter</c> expression may have; a larger one is refused with <c>400</c>.
    /// The default is 200.
    /// </summary>
    public int MaxFilterNodes { get; set; } = 200;

    /// <summary>
    /// Gets or sets the most navigations a <c>$filter</c> expression may have, counting each single-valued navigation
    /// and each <c>any</c> or <c>all</c> over a collection; a filter with more is refused with <c>400</c>. The default
    /// is 16.
    /// </summary>
    /// <remarks>
    /// Every navigation becomes a join or a subquery in SQL, and providers limit those (SQLite to 64 tables in a join),
    /// so a chain that stays under <see cref="MaxFilterNodes"/> could still fail in the database.
    /// </remarks>
    public int MaxFilterNavigations { get; set; } = 16;

    /// <summary>
    /// Gets or sets the most navigation segments a request path may have, each reference and each collection
    /// navigation counted, so <c>/Branches(1)/Accounts(1)/Postings(2)/Account</c> has three; a path with more is
    /// refused with <c>400</c>. The default is 4.
    /// </summary>
    /// <remarks>
    /// Each navigation of a path is a join in SQL. The next links of a nested <c>$expand</c> address paths as long as
    /// the request's path and its expand depth together, so the limit bounds those too.
    /// </remarks>
    public int MaxPathNavigations { get; set; } = 4;

    /// <summary>
    /// Gets or sets the most navigations one <c>$expand</c> may nest, so <c>Orders($expand=Lines)</c> is two deep; a
    /// deeper expansion is refused with <c>400</c> naming its path. The default is 3.
    /// </summary>
    /// <remarks>
    /// The request's own path counts too: its navigations and the expansion's depth together may not exceed
    /// <see cref="MaxPathNavigations"/>, because the next links of a nested expansion address paths that long.
    /// </remarks>
    public int MaxExpandDepth { get; set; } = 3;

    /// <summary>
    /// Gets or sets the most navigations one <c>$expand</c> may expand in all, nested ones included, so
    /// <c>Orders($expand=Lines),Addresses</c> is three; an expansion with more is refused with <c>400</c>. The default is 8.
    /// </summary>
    public int MaxExpandCount { get; set; } = 8;

    /// <summary>
    /// Gets or sets the most related entities one expanded collection writes per parent, at most <see cref="PageSize"/>;
    /// a collection with more gets its own next link. The default is 20.
    /// </summary>
    public int ExpandPageSize { get; set; } = 20;

    /// <summary>
    /// Gets or sets the most rows the shape of one expanded read may return, all levels together, counted from its
    /// limits: the page, each expanded page size and each nested <c>$top</c>. Sibling collections multiply, as the
    /// database joins them, so a request whose worst case is more is refused with <c>400</c> before anything is read.
    /// The default is 50,000, which holds 101 x 21 x 21 = 44,541 rows: a page of the default size with two collections
    /// of the default expanded page size, side by side or one inside the other.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The bound is on the rows returned, not on the rows the database scans to find them: limiting each parent's
    /// collection ranks all of that parent's related rows, so index the foreign key of every collection that is
    /// expanded. Where a collection is limited in memory rather than in the database (on SQLite by default, see
    /// <see cref="LimitNestedCollectionsInDatabase"/>), its read is not bounded at all: every related row is read and
    /// the collection is trimmed while writing.
    /// </para>
    /// <para>
    /// A nested next link is a top-level read of its collection, checked with the top-level page size
    /// (<see cref="PageSize"/> + 1 rows at its level rather than <see cref="ExpandPageSize"/> + 1), so a shape that is
    /// allowed on the first page can be refused when its nested link is followed. Raise this limit, or narrow the
    /// nested <c>$expand</c>, where that matters.
    /// </para>
    /// </remarks>
    public int MaxExpandRows { get; set; } = 50_000;

    /// <summary>
    /// Gets or sets whether an expanded collection that is limited (<c>$top</c>, <c>$skip</c> or a page) and has a
    /// navigation below it is limited in the database, with <c>APPLY</c> or <c>LATERAL</c>, rather than in memory
    /// while writing, for the whole endpoint. The default, <see langword="null"/>, decides by provider: in the
    /// database when the EF Core provider's name is one of <see cref="LateralJoinProviders"/> (SQL Server and
    /// PostgreSQL by default), in memory otherwise, which includes SQLite, any provider not listed there and a
    /// provider whose name is not known.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <see langword="true"/> or <see langword="false"/> takes precedence over <see cref="LateralJoinProviders"/>. A
    /// limited collection with no navigation below it is always limited in the database. Forcing
    /// <see langword="true"/> on a provider without <c>APPLY</c> or <c>LATERAL</c>, such as SQLite, makes a limited
    /// collection with a navigation below it fail with <c>500</c>.
    /// </para>
    /// <para>
    /// In memory, as on SQLite or an unlisted provider by default, the read of such a collection is unbounded: every
    /// related row of every parent is read, and <see cref="MaxExpandRows"/> does not bound it. In the database, the
    /// limit bounds the rows returned, not the rows scanned: index the foreign key of every collection that is
    /// expanded.
    /// </para>
    /// </remarks>
    public bool? LimitNestedCollectionsInDatabase { get; set; }

    /// <summary>
    /// Gets the EF Core providers, by their name as <c>DbContext.Database.ProviderName</c> gives it and compared
    /// case-sensitively, known to translate a limited collection with a navigation below it, with <c>APPLY</c> or
    /// <c>LATERAL</c>. Where <see cref="LimitNestedCollectionsInDatabase"/> is <see langword="null"/>, the default,
    /// such collections are limited in the database on these providers and in memory on every other. The default
    /// holds <c>Microsoft.EntityFrameworkCore.SqlServer</c> and <c>Npgsql.EntityFrameworkCore.PostgreSQL</c>.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Add a provider that translates them, such as <c>options.LateralJoinProviders.Add("Pomelo.EntityFrameworkCore.MySql")</c>
    /// for MySQL 8.0.14 or later, or remove one to have it limited in memory. An entry must not be
    /// <see langword="null"/> or blank.
    /// </para>
    /// <para>
    /// A provider that is not listed, SQLite among them, is limited in memory: correct on every provider, but the read
    /// of such a collection is unbounded, as <see cref="LimitNestedCollectionsInDatabase"/> describes. A listed
    /// provider that cannot translate them fails with <c>500</c> on such a collection.
    /// <see cref="LimitNestedCollectionsInDatabase"/>, when set, takes precedence over this set.
    /// </para>
    /// </remarks>
    public ISet<string> LateralJoinProviders { get; } = NestedCollectionPolicy.DefaultLateralJoinProviders();

    /// <summary>
    /// Gets or sets the most entities one response holds in all, nested ones included; a larger result is cut short
    /// at the top level and gets a next link, and one top-level entity that is more with its expansions is refused with
    /// <c>400</c>. The extra row read to learn whether a next page follows is not counted. It must be at least
    /// <see cref="PageSize"/>. The default is 10,000.
    /// </summary>
    public int MaxEntitiesPerResponse { get; set; } = 10_000;

    /// <summary>
    /// Gets or sets the largest request body, in bytes; a larger one is refused with <c>413</c>. The default is 1 MiB.
    /// </summary>
    /// <remarks>
    /// The limit is also set on the server's own request body limit where the server allows that, and enforced while
    /// the body is read, so a body without a <c>Content-Length</c> is held to it as well.
    /// </remarks>
    public long MaxBodySize { get; set; } = 1024 * 1024;

    /// <summary>
    /// Gets or sets the EDM namespace of the endpoint's <c>$metadata</c>, which also qualifies <c>@odata.type</c>, type
    /// casts, qualified operation calls, the schema names of the OpenAPI document and the proxies a client generates.
    /// The default, <see langword="null"/>, is the context's CLR namespace (<c>Default</c> for a context in the global
    /// namespace), as in 0.1.0; it never follows the namespace of an API class, so moving <see cref="ApiContextAttribute"/>
    /// from the context to an API class does not change the contract.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Set it when two contexts share a CLR namespace, or to keep an internal namespace out of the public contract.
    /// Two endpoints of one context may publish different namespaces; each gets a schema of its own, built from the
    /// one model, which is checked, and whose warnings are logged, once. Only the namespaces the endpoints publish are
    /// built, the default included, and each is built when the host starts, so that a model that cannot be served stops
    /// it; an endpoint mapped while the host starts, as in a <c>Startup</c> class's <c>Configure</c>, builds its schema
    /// when it is mapped.
    /// </para>
    /// <para>
    /// <see cref="ODataEndpointRouteBuilderExtensions.MapOData{TContext}"/> refuses, with an
    /// <see cref="ArgumentException"/>, a value that is not one or more identifiers separated by dots, as OData CSDL
    /// defines a namespace: each identifier starts with a letter or <c>_</c>, goes on with letters, digits, <c>_</c>,
    /// combining marks or connector punctuation, and is at most 128 characters long, and the whole namespace is at
    /// most 511 characters long. The empty string is refused. It also refuses the namespaces OData reserves,
    /// <c>Edm</c>, <c>odata</c>, <c>System</c> and <c>Transient</c>, and <c>Org.OData</c> and every namespace under it,
    /// such as <c>Org.OData.Core.V1</c>, in any casing, because a namespace that differs from a reserved one only in
    /// case confuses clients. The default is not checked: it is what 0.1.0 published.
    /// </para>
    /// </remarks>
    public string? Namespace { get; set; }

    /// <summary>
    /// Gets or sets a value indicating whether the endpoint serves its OpenAPI document at <c>$openapi</c>. The default is
    /// <see langword="true"/>.
    /// </summary>
    /// <remarks>
    /// The document is OpenAPI 3.1 JSON, or 3.0 with <c>?version=3.0</c>. Its server URL is <c>./</c>, which OpenAPI
    /// resolves against the document's own URL, so <c>/odata/$openapi</c> names <c>/odata/</c> behind any path base or
    /// forwarded prefix, and nothing of a request (its host, scheme, path base or headers) is kept in it. A tool that
    /// does not resolve a relative server against the document's URL needs an absolute server, set in
    /// <see cref="ConfigureOpenApi"/>. Serving it needs no caller values, as no operation runs. When disabled,
    /// <c>$openapi</c> is <c>404</c>, as any unknown segment.
    /// </remarks>
    public bool OpenApiEnabled { get; set; } = true;

    /// <summary>
    /// Gets or sets the host's hook on the OpenAPI document, such as to add a title, security schemes or headers. It
    /// runs once per OpenAPI version of this endpoint, on the document as it will be served, the first time that version
    /// is asked for. The default, <see langword="null"/>, changes nothing.
    /// </summary>
    /// <remarks>
    /// The document is built and the hook run on a request, and the result is kept; the first request of a version waits
    /// for the build, and concurrent first requests wait for the same build. When the hook throws, the request is
    /// answered with <c>500</c> and logged, nothing is kept, and the next request runs it again. When the conversion
    /// itself fails, which depends on the model alone, that is logged once and kept: every request of that version is
    /// answered with <c>500</c>, and the hook does not run.
    /// </remarks>
    public Action<OpenApiDocument>? ConfigureOpenApi { get; set; }

    /// <summary>
    /// Checks that every limit is positive, the page size at most <see cref="MaxPageSize"/>, no entry of
    /// <see cref="LateralJoinProviders"/> blank, and <see cref="Namespace"/>, when set, a valid EDM namespace that OData
    /// does not reserve.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">A limit is zero or negative, or the page size too large.</exception>
    /// <exception cref="ArgumentException">
    /// An entry of <see cref="LateralJoinProviders"/> is <see langword="null"/> or blank, or <see cref="Namespace"/> is
    /// not valid or reserved.
    /// </exception>
    internal void Validate()
    {
        NestedCollectionPolicy.ThrowIfBlank(LateralJoinProviders, nameof(ODataOptions));
        ValidateNamespace();

        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(PageSize);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(PageSize, MaxPageSize);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(MaxUrlLength);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(MaxFilterDepth);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(MaxFilterNodes);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(MaxFilterNavigations);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(MaxBodySize);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(MaxPathNavigations);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(MaxExpandDepth);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(MaxExpandCount);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(ExpandPageSize);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(MaxExpandRows);
        ArgumentOutOfRangeException.ThrowIfLessThan(MaxEntitiesPerResponse, PageSize);
    }

    /// <summary>
    /// Matches one or more simple identifiers of at most 128 characters, separated by dots.
    /// </summary>
    /// <returns>The expression.</returns>
    [GeneratedRegex(@"\A[\p{L}\p{Nl}_][\p{L}\p{Nl}\p{Nd}\p{Mn}\p{Mc}\p{Pc}\p{Cf}]{0,127}(?:\.[\p{L}\p{Nl}_][\p{L}\p{Nl}\p{Nd}\p{Mn}\p{Mc}\p{Pc}\p{Cf}]{0,127})*\z", RegexOptions.CultureInvariant)]
    private static partial Regex EdmNamespace();

    // OData CSDL 4.01, section 5: a namespace is simple identifiers separated by dots, at most 511 characters, and
    // Edm, odata, System, Transient and Org.OData (with what is under it) are reserved.
    private void ValidateNamespace()
    {
        if (Namespace is not { } value)
        {
            return;
        }

        if (value.Length > 511 || !EdmNamespace().IsMatch(value))
        {
            throw new ArgumentException(
                $"The namespace '{value}' is not valid: an EDM namespace is one or more identifiers separated by dots, such as 'Contoso.Shop'.",
                nameof(Namespace));
        }

        if (value.Equals("Edm", StringComparison.OrdinalIgnoreCase)
            || value.Equals("odata", StringComparison.OrdinalIgnoreCase)
            || value.Equals("System", StringComparison.OrdinalIgnoreCase)
            || value.Equals("Transient", StringComparison.OrdinalIgnoreCase)
            || value.Equals("Org.OData", StringComparison.OrdinalIgnoreCase)
            || value.StartsWith("Org.OData.", StringComparison.OrdinalIgnoreCase))
        {
            throw new ArgumentException($"The namespace '{value}' is reserved by OData.", nameof(Namespace));
        }
    }
}
