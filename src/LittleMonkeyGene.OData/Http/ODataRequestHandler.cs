using System.Diagnostics.CodeAnalysis;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Extensions;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.OData;
using Microsoft.OData.UriParser;

namespace LittleMonkeyGene;

/// <summary>
/// Serves every request under one OData prefix: checks the URL length, parses the URL against the EDM model,
/// builds the caller from the request and the host's values, dispatches on the kind of the last path segment, and
/// turns failures into OData error payloads: a parse error or an unsupported construct is <c>400</c>, an unknown path
/// <c>404</c>, anything else <c>500</c>, which is logged.
/// </summary>
/// <typeparam name="TContext">The database context whose entities the API exposes.</typeparam>
internal sealed class ODataRequestHandler<[DynamicallyAccessedMembers(Trimming.ContextMembers)] TContext>
    where TContext : DbContext
{
    private const string PathRouteValue = "path";

    // The syntactic parser spends about eight recursion steps per level of parentheses, function call or lambda.
    private const int RecursionStepsPerLevel = 8;

    // ODataUriParserSettings.DefaultFilterLimit, which ODataUriParser itself applies.
    private const int ParserDefaultFilterLimit = 800;

    private readonly ODataService<TContext> _service;
    private readonly string _prefix;
    private readonly Action<ODataCallerValues>? _values;
    private readonly ODataOptions _options;

    /// <summary>
    /// Initializes a new instance of the <see cref="ODataRequestHandler{TContext}"/> class.
    /// </summary>
    /// <param name="service">The schema, hook table and logger.</param>
    /// <param name="prefix">The route prefix, without leading or trailing slashes.</param>
    /// <param name="values">Adds the caller context values of a request; <see langword="null"/> for none.</param>
    /// <param name="options">The limits and defaults.</param>
    internal ODataRequestHandler(
        ODataService<TContext> service,
        string prefix,
        Action<ODataCallerValues>? values,
        ODataOptions options)
    {
        _service = service;
        _prefix = prefix;
        _values = values;
        _options = options;
    }

    /// <summary>
    /// Serves one request.
    /// </summary>
    /// <param name="http">The request.</param>
    /// <returns>A task that completes when the response is written.</returns>
    internal async Task HandleAsync(HttpContext http)
    {
        ArgumentNullException.ThrowIfNull(http);
        try
        {
            await DispatchAsync(http).ConfigureAwait(false);
        }
        catch (ODataTranslationException e)
        {
            await WriteErrorAsync(http, StatusCodes.Status400BadRequest, "BadRequest", e.Message).ConfigureAwait(false);
        }
        catch (ODataUnrecognizedPathException e)
        {
            await WriteErrorAsync(http, StatusCodes.Status404NotFound, "NotFound", e.Message).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (http.RequestAborted.IsCancellationRequested)
        {
            // The client went away; there is no one to answer.
        }
        catch (Exception e)
        {
            // Anything else is a server fault: logged, and answered without its detail.
            ODataLog.RequestFailed(_service.Logger, e, http.Request.Method, http.Request.Path);
            await WriteErrorAsync(
                http,
                StatusCodes.Status500InternalServerError,
                "InternalServerError",
                "The server could not process the request.").ConfigureAwait(false);
        }
    }

    private static async Task WriteErrorAsync(HttpContext http, int status, string code, string message)
    {
        if (http.Response.HasStarted)
        {
            // Part of a response is out; an error payload would corrupt it, so the client sees a broken response.
            http.Abort();
            return;
        }

        http.Response.Clear();
        await ODataErrors.WriteAsync(http, status, code, message).ConfigureAwait(false);
    }

    private static bool ParsesWithoutLimit(ODataSchema schema, string filter)
    {
        // Tells a filter that is only too deep from a malformed one, whose own parse error is the better message.
        try
        {
            new UriQueryExpressionParser(schema.Model, ParserDefaultFilterLimit).ParseFilter(filter);
            return true;
        }
        catch (ODataException)
        {
            return false;
        }
    }

    private static ODataTranslationException Unsupported(ODataPathSegment segment)
        => new($"The path segment '{segment.Identifier}' is not supported.");

    private static void RequireGet(HttpContext http, string what)
    {
        if (!HttpMethods.IsGet(http.Request.Method))
        {
            throw new ODataTranslationException($"{what} supports GET only.");
        }
    }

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
            throw new ODataTranslationException("The path addresses nothing.");
        }

        var last = path.LastSegment;
        foreach (var segment in path)
        {
            var supported = segment switch
            {
                EntitySetSegment or KeySegment or NavigationPropertySegment => true,
                CountSegment or MetadataSegment => segment == last,
                _ => false,
            };
            if (!supported)
            {
                throw Unsupported(segment);
            }
        }
    }

    // Reading and inserting arrive in later tasks. Until then each refuses with 400, after running the caller
    // context classes in an empty operation so that the caller is checked as it will be when the operation is real.
    private static Task ReadSetAsync(ODataRequest<TContext> request) => NotSupportedYetAsync(request, "Reading an entity set");

    private static Task ReadEntityAsync(ODataRequest<TContext> request) => NotSupportedYetAsync(request, "Reading an entity by key");

    private static Task ReadNavigationAsync(ODataRequest<TContext> request) => NotSupportedYetAsync(request, "Reading a navigation");

    private static Task CountAsync(ODataRequest<TContext> request) => NotSupportedYetAsync(request, "Counting");

    private static Task InsertAsync(ODataRequest<TContext> request) => NotSupportedYetAsync(request, "Inserting");

    private static async Task NotSupportedYetAsync(ODataRequest<TContext> request, string what)
    {
        IApiCaller caller = request.Caller;
        await caller.RunAsync(
            static (_, _) => null,
            static (_, _, _, _) => Task.FromResult(0),
            request.Http.RequestAborted).ConfigureAwait(false);
        throw new ODataTranslationException($"{what} is not supported yet.");
    }

    private async Task DispatchAsync(HttpContext http)
    {
        var target = http.Request.GetEncodedPathAndQuery();
        if (target.Length > _options.MaxUrlLength)
        {
            throw new ODataTranslationException($"The URL is longer than {_options.MaxUrlLength} characters.");
        }

        var schema = await _service.GetSchemaAsync().ConfigureAwait(false);
        var serviceRoot = ServiceRoot(http.Request);
        if (string.IsNullOrEmpty(http.GetRouteValue(PathRouteValue) as string))
        {
            RequireGet(http, "The service document");
            await ODataDocuments.WriteServiceDocumentAsync(http, schema, serviceRoot).ConfigureAwait(false);
            return;
        }

        var parser = new ODataUriParser(schema.Model, serviceRoot, new Uri(http.Request.GetEncodedUrl()));
        var path = Parse(http.Request, schema, parser);
        switch (path.LastSegment)
        {
            case MetadataSegment:
                RequireGet(http, "$metadata");
                await ODataDocuments.WriteMetadataAsync(http, schema).ConfigureAwait(false);
                return;
            case EntitySetSegment when HttpMethods.IsPost(http.Request.Method):
                await InsertAsync(new ODataRequest<TContext>(http, schema, parser, path, Caller(http))).ConfigureAwait(false);
                return;
        }

        RequireGet(http, $"The path '{path.LastSegment.Identifier}'");
        var request = new ODataRequest<TContext>(http, schema, parser, path, Caller(http));
        switch (path.LastSegment)
        {
            case EntitySetSegment:
                await ReadSetAsync(request).ConfigureAwait(false);
                break;
            case KeySegment:
                await ReadEntityAsync(request).ConfigureAwait(false);
                break;
            case NavigationPropertySegment:
                await ReadNavigationAsync(request).ConfigureAwait(false);
                break;
            case CountSegment:
                await CountAsync(request).ConfigureAwait(false);
                break;
            default:
                throw Unsupported(path.LastSegment);
        }
    }

    private ODataPath Parse(HttpRequest request, ODataSchema schema, ODataUriParser parser)
    {
        // An unknown path stays ODataUnrecognizedPathException (404); every other parse error names the problem (400).
        try
        {
            var path = parser.ParsePath();
            CheckSegments(path);
            if (path.LastSegment is not MetadataSegment)
            {
                CheckFilterDepth(request, schema);
                ParseQueryOptions(parser);
            }

            return path;
        }
        catch (ODataException e) when (e is not ODataUnrecognizedPathException)
        {
            throw new ODataTranslationException(e.Message, e);
        }
    }

    private void CheckFilterDepth(HttpRequest request, ODataSchema schema)
    {
        // ODataLib 9 keeps the URI parser's filter limit internal (default 800), so the raw $filter is first run through
        // the public syntactic parser with the configured limit, in nesting levels converted to recursion steps.
        var limit = (_options.MaxFilterDepth + 1) * RecursionStepsPerLevel;
        foreach (var (name, values) in request.Query)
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
                    new UriQueryExpressionParser(schema.Model, limit).ParseFilter(filter);
                }
                catch (ODataException) when (ParsesWithoutLimit(schema, filter))
                {
                    throw new ODataTranslationException($"The $filter is nested deeper than {_options.MaxFilterDepth} levels.");
                }
            }
        }
    }

    private Uri ServiceRoot(HttpRequest request)
    {
        // Taken from the request path rather than the configured prefix, so that its casing matches the URL's.
        var path = request.Path.Value ?? string.Empty;
        var root = path.Length > _prefix.Length ? path[..(_prefix.Length + 1)] : path;
        return new Uri(UriHelper.BuildAbsolute(request.Scheme, request.Host, request.PathBase, new PathString(root + "/")));
    }

    private ApiCaller<TContext> Caller(HttpContext http)
    {
        // The user is taken before the host's callback runs, so the callback cannot change it through Http.User.
        var user = http.User;
        var values = new ODataCallerValues(http);
        _values?.Invoke(values);
        return RequestCallers.Create<TContext>(http.RequestServices, _service.Model, user, values.Values);
    }
}
