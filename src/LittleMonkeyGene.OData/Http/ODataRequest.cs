using System.Diagnostics.CodeAnalysis;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.OData;
using Microsoft.OData.UriParser;

namespace LittleMonkeyGene;

/// <summary>
/// One parsed OData request on its way to the handler of its kind.
/// </summary>
/// <typeparam name="TContext">The database context whose entities the API exposes.</typeparam>
/// <param name="Http">The request.</param>
/// <param name="Schema">The EDM model and its entity sets.</param>
/// <param name="Parser">The parser, which holds the parsed query options.</param>
/// <param name="Path">The parsed path.</param>
/// <param name="Caller">The caller, whose operations run in the request's scope.</param>
/// <param name="Options">The limits and defaults of the endpoint.</param>
/// <param name="Logger">The adapter's logger.</param>
internal sealed record ODataRequest<[DynamicallyAccessedMembers(Trimming.ContextMembers)] TContext>(
    HttpContext Http,
    ODataSchema Schema,
    ODataUriParser Parser,
    ODataPath Path,
    ApiCaller<TContext> Caller,
    ODataOptions Options,
    ILogger Logger)
    where TContext : DbContext
{
    /// <summary>
    /// Gets the navigations the request's filters may still use: one budget for the top-level <c>$filter</c> and every
    /// nested one, from <see cref="ODataOptions.MaxFilterNavigationCount"/>.
    /// </summary>
    internal FilterBudget Filters { get; } = new(Options.MaxFilterNavigationCount);

    /// <summary>
    /// Makes the URI as the writers need it: the service root, the path and the parsed <c>$select</c>.
    /// </summary>
    /// <returns>The URI.</returns>
    internal ODataUri ParsedUri()
        => new()
        {
            ServiceRoot = Parser.ServiceRoot,
            Path = Path,
            SelectAndExpand = Parser.ParseSelectAndExpand(),
        };
}
