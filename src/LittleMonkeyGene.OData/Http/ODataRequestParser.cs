using Microsoft.AspNetCore.Http;
using Microsoft.OData;
using Microsoft.OData.Edm;
using Microsoft.OData.UriParser;

namespace LittleMonkeyGene;

/// <summary>
/// Parses a request URL against the EDM model, without HTTP, in two steps, between which dispatch answers the method
/// and checks the query-option rules (<see cref="QueryOptionRules"/>). <see cref="ParsePath"/> refuses, in this order,
/// the path (an unknown one <c>404</c>, a malformed one <c>400</c>), a path that starts at a nested-only set
/// (<c>404</c>), a write past an entity set and a key (<c>400</c>), a segment the endpoint does not serve, and a path
/// with more navigations than <see cref="ODataOptions.MaxPathNavigations"/> (<c>400</c>). <see cref="ParseOptions"/>
/// then refuses a <c>$filter</c> nested too deep and the query options as ODataLib parses them (<c>400</c>).
/// </summary>
internal sealed class ODataRequestParser
{
    // The syntactic parser spends about eight recursion steps per level of parentheses, function call or lambda.
    private const int RecursionStepsPerLevel = 8;

    // ODataUriParserSettings.DefaultFilterLimit, which ODataUriParser itself applies.
    private const int ParserDefaultFilterLimit = 800;

    private readonly ODataSchema _schema;
    private readonly ODataOptions _options;

    /// <summary>
    /// Initializes a new instance of the <see cref="ODataRequestParser"/> class.
    /// </summary>
    /// <param name="schema">The EDM model and its entity sets and operations.</param>
    /// <param name="options">The limits of the endpoint.</param>
    internal ODataRequestParser(ODataSchema schema, ODataOptions options)
    {
        ArgumentNullException.ThrowIfNull(schema);
        ArgumentNullException.ThrowIfNull(options);
        _schema = schema;
        _options = options;
    }

    /// <summary>
    /// Parses and checks the path of one request URL; its query options are left to <see cref="ParseOptions"/>.
    /// </summary>
    /// <param name="method">The request's method, as sent.</param>
    /// <param name="serviceRoot">The service root, with its trailing slash.</param>
    /// <param name="encodedUrl">The full encoded URL of the request, under <paramref name="serviceRoot"/>.</param>
    /// <returns>The parsed request, whose parser has not yet parsed the query options.</returns>
    /// <exception cref="ODataUnrecognizedPathException">The path names something the model does not have, or starts
    /// at a nested-only set (<c>404</c>).</exception>
    /// <exception cref="ODataRequestException">The path is refused (<c>400</c>), or something follows an operation
    /// (<c>404</c>).</exception>
    internal ParsedRequest ParsePath(string method, Uri serviceRoot, string encodedUrl)
    {
        ArgumentNullException.ThrowIfNull(method);
        ArgumentNullException.ThrowIfNull(serviceRoot);
        ArgumentNullException.ThrowIfNull(encodedUrl);
        var parser = new ODataUriParser(_schema.Model, serviceRoot, new Uri(encodedUrl))
        {
            // Operations resolve by their name alone and qualified, as Core.DefaultNamespace announces; names and
            // option names still match case-insensitively when no exact match exists, as with the default resolver.
            Resolver = new OperationUriResolver(),
        };

        // A backstop one above the limits: the translator checks them itself, and names the path or option it refuses.
        parser.Settings.MaximumExpansionDepth = _options.MaxExpandDepth + 1;
        parser.Settings.MaximumExpansionCount = _options.MaxExpandCount + 1;
        var path = CheckPath(method, encodedUrl, parser);
        var navigations = ODataPaths.CheckNavigations(path, _options);
        var operationSegment = OperationSegment(path);
        var shape = path switch
        {
            { LastSegment: MetadataSegment } => RequestShape.Metadata,
            [EntitySetSegment] => RequestShape.EntitySet,
            [EntitySetSegment, KeySegment] => RequestShape.Entity,
            _ => RequestShape.Other,
        };
        var all = path.ToList();
        var countOnly = all is [.., CountSegment];
        var segments = countOnly ? all[..^1] : all;
        var single = segments.Count > 0 && segments[^1] switch
        {
            KeySegment => true,
            NavigationPropertySegment navigation => !navigation.NavigationProperty.Type.IsCollection(),
            _ => false,
        };
        return new ParsedRequest(
            parser,
            path,
            shape,
            single,
            countOnly,
            navigations,
            operationSegment,
            operationSegment is null ? null : Descriptor(operationSegment),
            shape is RequestShape.EntitySet or RequestShape.Entity ? (EntitySetSegment)all[0] : null,
            shape is RequestShape.Entity ? (KeySegment)all[1] : null);
    }

    /// <summary>
    /// Parses the query options of a request whose path <see cref="ParsePath"/> parsed, on its parser, which keeps them
    /// for the handlers: first a <c>$filter</c> nested deeper than <see cref="ODataOptions.MaxFilterDepth"/> is refused,
    /// then ODataLib parses and binds every option it knows, so that a malformed one is refused before any operation
    /// runs. Never called for <c>$metadata</c>, whose options are ignored.
    /// </summary>
    /// <param name="request">The parsed path.</param>
    /// <param name="query">The request's query options.</param>
    /// <exception cref="ODataRequestException">A query option is refused (<c>400</c>).</exception>
    /// <exception cref="ODataUnrecognizedPathException">ODataLib refuses an option as an unknown path
    /// (<c>404</c>).</exception>
    internal void ParseOptions(ParsedRequest request, IQueryCollection query)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(query);
        try
        {
            CheckFilterDepth(query);
            ParseQueryOptions(request.Parser);
        }
        catch (ODataException e) when (e is not ODataUnrecognizedPathException)
        {
            throw ODataRequestException.BadRequest(e.Message, e);
        }
    }

    private static ODataRequestException Unsupported(ODataPathSegment segment)
        => ODataRequestException.BadRequest($"The path segment '{segment.Identifier}' is not supported.");

    private static void ParseQueryOptions(ODataUriParser parser)
    {
        // Parsed up front so that a malformed option is refused before any operation runs.
        parser.ParseFilter();
        parser.ParseOrderBy();
        parser.ParseSelectAndExpand();
        parser.ParseTop();
        parser.ParseSkip();
        parser.ParseCount();
    }

    private static void CheckSegments(ODataPath path)
    {
        if (path.Count == 0)
        {
            throw ODataRequestException.BadRequest("The path addresses nothing.");
        }

        var segments = path.ToList();
        for (var i = 0; i < segments.Count; i++)
        {
            var segment = segments[i];
            if (Operation(segment) is { } operation)
            {
                // Only $count may follow an operation, and only a composable function that returns a collection.
                var last = i == segments.Count - 1
                    || (i == segments.Count - 2 && segments[i + 1] is CountSegment && operation is IEdmFunction { IsComposable: true } && operation.ReturnType.IsCollection());
                if (!last)
                {
                    throw ODataRequestException.NotFound($"Nothing can follow the operation {operation.Name} in the path.");
                }

                return;
            }

            var supported = segment switch
            {
                EntitySetSegment or KeySegment or NavigationPropertySegment => true,
                CountSegment or MetadataSegment => i == segments.Count - 1,
                _ => false,
            };
            if (!supported)
            {
                throw Unsupported(segment);
            }
        }
    }

    /// <summary>
    /// Gives the function or action of an operation or operation import segment.
    /// </summary>
    private static IEdmOperation? Operation(ODataPathSegment segment) => segment switch
    {
        OperationSegment operation => operation.Operations.First(),
        OperationImportSegment import => import.OperationImports.First().Operation,
        _ => null,
    };

    /// <summary>
    /// Gives the operation segment a path ends in, alone or followed by <c>$count</c>, or <see langword="null"/>.
    /// </summary>
    private static ODataPathSegment? OperationSegment(ODataPath path)
    {
        var segments = path.ToList();
        return segments.Count switch
        {
            > 0 when Operation(segments[^1]) is not null => segments[^1],
            > 1 when segments[^1] is CountSegment && Operation(segments[^2]) is not null => segments[^2],
            _ => null,
        };
    }

    /// <summary>
    /// Refuses a <c>PATCH</c>, <c>PUT</c> or <c>DELETE</c> of a path that goes on past an entity set and a key, before
    /// its segments are checked, so that the answer gives the reason: a navigation after the key, or any other segment,
    /// such as a property.
    /// </summary>
    private static void CheckWritePath(ODataPath path, string method)
    {
        // A path that ends in an operation is the operation's, which answers a write method with 405.
        var write = HttpMethods.IsPatch(method) || HttpMethods.IsPut(method) || HttpMethods.IsDelete(method);
        if (write && path is [EntitySetSegment, KeySegment, var next, ..] && OperationSegment(path) is null)
        {
            throw ODataRequestException.BadRequest(next is NavigationPropertySegment
                ? "Writes through a navigation are not supported; address the entity through its own entity set."
                : "Only an entity set and a key accept PATCH, PUT and DELETE.");
        }
    }

    /// <summary>
    /// Splits the request's path, relative to the service root, into its segments, and gives its query string with
    /// its <c>?</c>, or an empty string; <see langword="null"/> when the URL is not under the service root.
    /// </summary>
    private static (List<string> Segments, string Query)? RelativeSegments(string url, Uri serviceRoot)
    {
        var root = serviceRoot.AbsoluteUri;
        if (!url.StartsWith(root, StringComparison.Ordinal))
        {
            return null;
        }

        var query = url.IndexOf('?', StringComparison.Ordinal);
        return query < 0
            ? (OperationPrefix.Split(url[root.Length..]), string.Empty)
            : (OperationPrefix.Split(url[root.Length..query]), url[query..]);
    }

    /// <summary>
    /// Builds ODataLib's own answer to a path that starts at a set it does not know, for a nested-only set, which is
    /// in the model only as the target of navigations; its resource string is internal to ODataLib. The segment is
    /// named as the client typed it, unescaped and cut before any key (an escaped one too), as ODataLib names an
    /// unknown one, so that its casing does not tell that the set exists.
    /// </summary>
    private static ODataUnrecognizedPathException UnknownSegment(string url, Uri serviceRoot, IEdmEntitySet set)
    {
        var typed = set.Name;
        if (RelativeSegments(url, serviceRoot) is { } relative)
        {
            var first = Uri.UnescapeDataString(relative.Segments[0]);
            var open = first.IndexOf('(', StringComparison.Ordinal);
            typed = open < 0 ? first : first[..open];
        }

        return new($"Resource not found for the segment '{typed}'.");
    }

    /// <summary>
    /// Runs the checks of the path in their order; an unknown path stays <see cref="ODataUnrecognizedPathException"/>
    /// (<c>404</c>), and every other parse error names the problem (<c>400</c>).
    /// </summary>
    private ODataPath CheckPath(string method, string url, ODataUriParser parser)
    {
        try
        {
            var path = ParseSegments(url, parser);
            RefuseNestedOnlyRoot(url, path, parser.ServiceRoot);
            CheckWritePath(path, method);
            CheckSegments(path);
            return path;
        }
        catch (ODataException e) when (e is not ODataUnrecognizedPathException)
        {
            throw ODataRequestException.BadRequest(e.Message, e);
        }
    }

    /// <summary>
    /// Gives the descriptor of the operation an operation segment names.
    /// </summary>
    private ODataOperation Descriptor(ODataPathSegment operationSegment)
        => (operationSegment is OperationImportSegment import
                ? _schema.FindOperation(import.OperationImports.First())
                : _schema.FindOperation(Operation(operationSegment)!))
            ?? throw new InvalidOperationException($"The operation segment '{operationSegment.Identifier}' has no descriptor.");

    /// <summary>
    /// Refuses a path that starts at a nested-only entity set, whatever follows it and whatever the method: the set is
    /// in the model only as the target of navigations, so it is answered as ODataLib answers a set it does not know.
    /// </summary>
    private void RefuseNestedOnlyRoot(string url, ODataPath path, Uri serviceRoot)
    {
        if (path.FirstSegment is EntitySetSegment { EntitySet: { } set } && _schema.IsNestedOnly(set))
        {
            throw UnknownSegment(url, serviceRoot, set);
        }
    }

    /// <summary>
    /// Parses the path. ODataLib refuses most segments after an operation itself, as a malformed URI or an unknown
    /// segment; when the path parses up to an operation and no further, the answer is the operation's <c>404</c>. A
    /// refused path that starts at a nested-only set is answered as one that starts at an unknown set, whatever else
    /// is wrong with it.
    /// </summary>
    private ODataPath ParseSegments(string url, ODataUriParser parser)
    {
        try
        {
            return parser.ParsePath();
        }
        catch (ODataException) when (NestedOnlyStart(url, parser.ServiceRoot) is { } set)
        {
            throw UnknownSegment(url, parser.ServiceRoot, set);
        }
        catch (ODataException) when (FollowedOperation(url, parser.ServiceRoot) is { } name)
        {
            throw ODataRequestException.NotFound($"Nothing can follow the operation {name} in the path.");
        }
    }

    /// <summary>
    /// Gives the nested-only set a refused path starts at, by parsing its first segment alone; otherwise
    /// <see langword="null"/>. Without nested-only sets the path is not parsed again.
    /// </summary>
    private IEdmEntitySet? NestedOnlyStart(string url, Uri serviceRoot)
    {
        if (!_schema.HasNestedOnlySets || RelativeSegments(url, serviceRoot) is not { } relative)
        {
            return null;
        }

        try
        {
            var start = new Uri(serviceRoot.AbsoluteUri + relative.Segments[0]);
            var path = new ODataUriParser(_schema.Model, serviceRoot, start) { Resolver = new OperationUriResolver() }.ParsePath();
            return path.FirstSegment is EntitySetSegment { EntitySet: { } set } && _schema.IsNestedOnly(set) ? set : null;
        }
        catch (ODataException)
        {
            return null;
        }
    }

    /// <summary>
    /// Gives the name of the operation a refused path goes on past: the path up to its first segment that names an
    /// operation is parsed once more, and the name is given when that start ends in an operation; otherwise
    /// <see langword="null"/>. A refused path naming no operation is not parsed again.
    /// </summary>
    private string? FollowedOperation(string url, Uri serviceRoot)
    {
        if (RelativeSegments(url, serviceRoot) is not var (segments, query)
            || OperationPrefix.Length(segments, _schema.IsOperationName) is not { } count)
        {
            return null;
        }

        var start = new Uri(serviceRoot.AbsoluteUri + string.Join('/', segments.Take(count)) + query);
        try
        {
            var path = new ODataUriParser(_schema.Model, serviceRoot, start) { Resolver = new OperationUriResolver() }.ParsePath();
            return Operation(path.LastSegment)?.Name;
        }
        catch (ODataException)
        {
            return null;
        }
    }

    private bool ParsesWithoutLimit(string filter)
    {
        // Tells a filter that is only too deep from a malformed one, whose own parse error is the better message.
        try
        {
            new UriQueryExpressionParser(_schema.Model, ParserDefaultFilterLimit).ParseFilter(filter);
            return true;
        }
        catch (ODataException)
        {
            return false;
        }
    }

    private void CheckFilterDepth(IQueryCollection query)
    {
        // ODataLib 9 keeps the URI parser's filter limit internal (default 800), so the raw $filter is first run through
        // the public syntactic parser with the configured limit, in nesting levels converted to recursion steps.
        var limit = (_options.MaxFilterDepth + 1) * RecursionStepsPerLevel;
        foreach (var (name, values) in query)
        {
            if (!string.Equals(name, "$filter", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            foreach (var filter in values)
            {
                if (string.IsNullOrEmpty(filter))
                {
                    continue;
                }

                try
                {
                    new UriQueryExpressionParser(_schema.Model, limit).ParseFilter(filter);
                }
                catch (ODataException) when (ParsesWithoutLimit(filter))
                {
                    throw ODataRequestException.BadRequest($"The $filter is nested deeper than {_options.MaxFilterDepth} levels.");
                }
            }
        }
    }
}
