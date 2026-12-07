using System.Globalization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Extensions;
using Microsoft.EntityFrameworkCore;

namespace LittleMonkeyGene;

/// <summary>
/// The paging options of a request: <c>$top</c>, <c>$skip</c> and <c>$count</c>, each checked to fit an int.
/// </summary>
/// <param name="Skip">The number of rows to skip, <c>$skip</c>, or zero.</param>
/// <param name="Top">The client's <c>$top</c>, or <see langword="null"/> when it gave none.</param>
/// <param name="Count">Whether the client asked for <c>$count=true</c>.</param>
internal readonly record struct ODataWindow(int Skip, int? Top, bool Count)
{
    /// <summary>
    /// Reads the paging options of a request.
    /// </summary>
    /// <typeparam name="TContext">The database context whose entities the API exposes.</typeparam>
    /// <param name="request">The request.</param>
    /// <returns>The window.</returns>
    /// <exception cref="ODataRequestException">An option is greater than an int can hold.</exception>
    internal static ODataWindow From<TContext>(ODataRequest<TContext> request)
        where TContext : DbContext
        => new(
            Fit(request.Parser.ParseSkip(), "$skip") ?? 0,
            Fit(request.Parser.ParseTop(), "$top"),
            request.Parser.ParseCount() == true);

    /// <summary>
    /// Gets the size of a page: the client's <c>$top</c>, but never more than the server's page size.
    /// </summary>
    /// <param name="serverPageSize">The server's page size.</param>
    /// <returns>The page size.</returns>
    internal int PageSize(int serverPageSize) => Math.Min(Top ?? serverPageSize, serverPageSize);

    /// <summary>
    /// Pages an ordered query: skips <see cref="Skip"/> rows and takes one more than the page, to learn whether another
    /// page follows.
    /// </summary>
    /// <typeparam name="T">The entity type of the query.</typeparam>
    /// <param name="ordered">The query, with its filter and ordering.</param>
    /// <param name="size">The size of the page, as <see cref="PageSize"/> gives it.</param>
    /// <returns>The paged query.</returns>
    internal ApiQuery<T> Page<T>(ApiQuery<T> ordered, int size)
        where T : class
    {
        ArgumentNullException.ThrowIfNull(ordered);
        var page = Skip > 0 ? ordered.Skip(Skip) : ordered;
        return page.Take(size + 1);
    }

    /// <summary>
    /// Cuts the rows read with <see cref="Page"/> to the page, and makes the next link when more remain and the
    /// client's <c>$top</c> does not stop there.
    /// </summary>
    /// <typeparam name="TRow">The type of the rows.</typeparam>
    /// <param name="rows">The rows read: at most one more than the page.</param>
    /// <param name="size">The size of the page.</param>
    /// <param name="request">The request, from which the next link is made.</param>
    /// <returns>The rows of the page, and the next link or <see langword="null"/> when this is the last page.</returns>
    internal (IReadOnlyList<TRow> Rows, Uri? NextLink) Cut<TRow>(IReadOnlyList<TRow> rows, int size, HttpRequest request)
    {
        ArgumentNullException.ThrowIfNull(rows);
        ArgumentNullException.ThrowIfNull(request);
        if (rows.Count <= size)
        {
            return (rows, null);
        }

        var more = Top is not { } top || top > size;
        return ([.. rows.Take(size)], more ? NextLink(request, size) : null);
    }

    /// <summary>
    /// Makes the link to the page after one of the given size: absolute, from the request's own path (with an
    /// operation's segment and parameters), keeping the options that shape the result and the parameter aliases,
    /// skipping what has been served and carrying the client's remaining <c>$top</c>.
    /// </summary>
    /// <param name="request">The request.</param>
    /// <param name="size">The size of the page just served.</param>
    /// <returns>The link.</returns>
    internal Uri NextLink(HttpRequest request, int size)
    {
        // The request's query collection matches names case-insensitively, as ODataLib does, so $FILTER is kept
        // too; it is written back under its canonical name.
        var query = new List<KeyValuePair<string, string?>>();
        foreach (var name in new[] { "$filter", "$orderby", "$select", "$expand", "$count" })
        {
            if (request.Query.TryGetValue(name, out var values))
            {
                query.Add(new(name, values.ToString()));
            }
        }

        // The parameter aliases of an operation's parameters and of the options: the path repeats the call as written.
        foreach (var (name, values) in request.Query)
        {
            // A repeated alias keeps its last value.
            if (name.StartsWith('@') && values.Count > 0)
            {
                query.Add(new(name, values[^1]));
            }
        }

        query.Add(new("$skip", checked(Skip + size).ToString(CultureInfo.InvariantCulture)));
        if (Top is { } top)
        {
            query.Add(new("$top", (top - size).ToString(CultureInfo.InvariantCulture)));
        }

        return new Uri(UriHelper.BuildAbsolute(request.Scheme, request.Host, request.PathBase, request.Path, QueryString.Create(query)));
    }

    private static int? Fit(long? value, string option)
        => value switch
        {
            null => null,
            <= int.MaxValue => (int)value,
            _ => throw ODataRequestException.BadRequest($"The query option '{option}' must not be greater than {int.MaxValue}."),
        };
}
