using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using Microsoft.OData;
using Microsoft.OData.UriParser;

namespace LittleMonkeyGene;

/// <summary>
/// One parsed OData request on its way to the handler of its kind.
/// </summary>
/// <param name="Http">The request.</param>
/// <param name="Schema">The EDM model and its entity sets.</param>
/// <param name="Parsed">The parsed and checked URL: its path, its query options and the facts about its path.</param>
/// <param name="Caller">The caller, whose operations run in the request's scope.</param>
/// <param name="Options">The limits and defaults of the endpoint.</param>
/// <param name="Logger">The adapter's logger.</param>
internal sealed record ODataRequest(
    HttpContext Http,
    ODataSchema Schema,
    ParsedRequest Parsed,
    IOperationCaller Caller,
    ODataOptions Options,
    ILogger Logger)
{
    /// <summary>
    /// Gets the parser, which holds the parsed query options.
    /// </summary>
    internal ODataUriParser Parser => Parsed.Parser;

    /// <summary>
    /// Gets the parsed path.
    /// </summary>
    internal ODataPath Path => Parsed.Path;

    /// <summary>
    /// Gets the navigations the request's filters may still use: one budget for the top-level <c>$filter</c> and every
    /// nested one, from <see cref="ODataOptions.MaxFilterNavigations"/>.
    /// </summary>
    internal FilterBudget Filters { get; } = new(Options.MaxFilterNavigations);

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
