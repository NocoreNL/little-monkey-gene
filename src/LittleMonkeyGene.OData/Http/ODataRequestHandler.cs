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
/// builds the caller from the request and the host's values, dispatches on the path and the method, and
/// turns failures into OData error payloads: a parse error, an unsupported construct or a request the host's callback
/// refuses is <c>400</c>, a method the path does not support <c>405</c>, a body that is too large <c>413</c>, a body that
/// is not OData JSON <c>415</c>, an
/// unknown path <c>404</c>, anything else <c>500</c>, which is logged.
/// </summary>
/// <typeparam name="TContext">The database context whose entities the API exposes.</typeparam>
internal sealed class ODataRequestHandler<[DynamicallyAccessedMembers(Trimming.ContextMembers)] TContext>
    where TContext : DbContext
{
    private const string PathRouteValue = "path";

    // The methods an entity set and an entity by key accept, as the Allow header of a 405 lists them.
    private const string SetMethods = "GET, POST";
    private const string KeyMethods = "GET, PATCH, PUT, DELETE";

    // The syntactic parser spends about eight recursion steps per level of parentheses, function call or lambda.
    private const int RecursionStepsPerLevel = 8;

    // ODataUriParserSettings.DefaultFilterLimit, which ODataUriParser itself applies.
    private const int ParserDefaultFilterLimit = 800;

    private readonly ODataService<TContext> _service;
    private readonly string _prefix;
    private readonly Action<HttpContext, CallerValues<TContext>>? _values;
    private readonly ODataOptions _options;
    private int _limitingLogged;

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
        Action<HttpContext, CallerValues<TContext>>? values,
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
        catch (ODataRequestException e)
        {
            await WriteErrorAsync(http, e.StatusCode, e.Code, e.Message, e.Allow).ConfigureAwait(false);
        }
        catch (ODataBadRequestException e)
        {
            await WriteErrorAsync(http, StatusCodes.Status400BadRequest, "BadRequest", e.Message).ConfigureAwait(false);
        }
        catch (BadHttpRequestException e) when (e.StatusCode == StatusCodes.Status413PayloadTooLarge)
        {
            // The server's own body limit, which the adapter lowers to MaxBodySize where it can.
            await WriteErrorAsync(http, StatusCodes.Status413PayloadTooLarge, "PayloadTooLarge", "The request body is too large.").ConfigureAwait(false);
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

    private static async Task WriteErrorAsync(HttpContext http, int status, string code, string message, string? allow = null)
    {
        if (http.Response.HasStarted)
        {
            // Part of a response is out; an error payload would corrupt it, so the client sees a broken response.
            http.Abort();
            return;
        }

        http.Response.Clear();
        if (allow is not null)
        {
            http.Response.Headers.Allow = allow;
        }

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

    private static ODataRequestException Unsupported(ODataPathSegment segment)
        => ODataRequestException.BadRequest($"The path segment '{segment.Identifier}' is not supported.");

    private static void RequireGet(HttpContext http, string what)
    {
        if (!HttpMethods.IsGet(http.Request.Method))
        {
            throw ODataRequestException.MethodNotAllowed(HttpMethods.Get, $"{what} supports GET only.");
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

    private static void RefuseExpandForms(HttpRequest request)
    {
        // Matched like the other system options, case-insensitively, before ODataLib parses what it would turn into
        // something else (* is the expansion of every navigation) or refuse without naming the option ($levels).
        foreach (var (name, values) in request.Query)
        {
            if (string.Equals(name, "$expand", StringComparison.OrdinalIgnoreCase))
            {
                ExpandText.Refuse(values);
            }
        }
    }

    private static void CheckSegments(ODataPath path)
    {
        if (path.Count == 0)
        {
            throw ODataRequestException.BadRequest("The path addresses nothing.");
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

    /// <summary>
    /// Refuses a <c>PATCH</c>, <c>PUT</c> or <c>DELETE</c> of a path that goes on past an entity set and a key, before
    /// its segments are checked, so that the answer gives the reason: a navigation after the key, or any other segment,
    /// such as a property.
    /// </summary>
    private static void CheckWritePath(ODataPath path, string method)
    {
        var write = HttpMethods.IsPatch(method) || HttpMethods.IsPut(method) || HttpMethods.IsDelete(method);
        if (write && path is [EntitySetSegment, KeySegment, var next, ..])
        {
            throw ODataRequestException.BadRequest(next is NavigationPropertySegment
                ? "Writes through a navigation are not supported; address the entity through its own entity set."
                : "Only an entity set and a key accept PATCH, PUT and DELETE.");
        }
    }

    // Logged once, when the schema is first used, so that an operator sees which path expanded collections take.
    private void LogLimiting(ODataSchema schema)
    {
        if (Interlocked.Exchange(ref _limitingLogged, 1) == 0 && _service.Logger.IsEnabled(Microsoft.Extensions.Logging.LogLevel.Information))
        {
            ODataLog.NestedCollectionsLimited(
                _service.Logger,
                ExpandTranslator.LimitsInDatabase(_options, schema.ProviderName),
                schema.ProviderName ?? "unknown",
                ExpandTranslator.IsLateralJoinProvider(_options, schema.ProviderName) ? "is in" : "is not in",
                _options.LimitNestedCollectionsInDatabase?.ToString() ?? "default");
        }
    }

    private async Task DispatchAsync(HttpContext http)
    {
        var target = http.Request.GetEncodedPathAndQuery();
        if (target.Length > _options.MaxUrlLength)
        {
            throw ODataRequestException.BadRequest($"The URL is longer than {_options.MaxUrlLength} characters.");
        }

        var schema = await _service.GetSchemaAsync().ConfigureAwait(false);
        LogLimiting(schema);
        var serviceRoot = ServiceRoot(http.Request);
        if (string.IsNullOrEmpty(http.GetRouteValue(PathRouteValue) as string))
        {
            RequireGet(http, "The service document");
            await ODataDocuments.WriteServiceDocumentAsync(http, schema, serviceRoot).ConfigureAwait(false);
            return;
        }

        var parser = new ODataUriParser(schema.Model, serviceRoot, new Uri(http.Request.GetEncodedUrl()));

        // A backstop one above the limits: the translator checks them itself, and names the path or option it refuses.
        parser.Settings.MaximumExpansionDepth = _options.MaxExpandDepth + 1;
        parser.Settings.MaximumExpansionCount = _options.MaxExpandCount + 1;
        var path = Parse(http.Request, schema, parser);
        if (path.LastSegment is MetadataSegment)
        {
            RequireGet(http, "$metadata");
            await ODataDocuments.WriteMetadataAsync(http, schema).ConfigureAwait(false);
            return;
        }

        var method = http.Request.Method;
        var write = HttpMethods.IsPatch(method) || HttpMethods.IsPut(method) || HttpMethods.IsDelete(method);
        switch (path)
        {
            case [EntitySetSegment] when HttpMethods.IsPost(method):
                await InsertHandler.InsertAsync(new ODataRequest<TContext>(http, schema, parser, path, Caller(http), _options, _service.Logger)).ConfigureAwait(false);
                return;
            case [EntitySetSegment set] when write:
                throw ODataRequestException.MethodNotAllowed(SetMethods, $"The entity set '{set.Identifier}' supports {SetMethods} only.");
            case [EntitySetSegment, KeySegment] when HttpMethods.IsPatch(method):
                await UpdateHandler.UpdateAsync(new ODataRequest<TContext>(http, schema, parser, path, Caller(http), _options, _service.Logger), replace: false).ConfigureAwait(false);
                return;
            case [EntitySetSegment, KeySegment] when HttpMethods.IsPut(method):
                await UpdateHandler.UpdateAsync(new ODataRequest<TContext>(http, schema, parser, path, Caller(http), _options, _service.Logger), replace: true).ConfigureAwait(false);
                return;
            case [EntitySetSegment, KeySegment] when HttpMethods.IsDelete(method):
                await DeleteHandler.DeleteAsync(new ODataRequest<TContext>(http, schema, parser, path, Caller(http), _options, _service.Logger)).ConfigureAwait(false);
                return;
            case [EntitySetSegment set, KeySegment] when !HttpMethods.IsGet(method):
                throw ODataRequestException.MethodNotAllowed(KeyMethods, $"An entity of '{set.Identifier}' by key supports {KeyMethods} only.");
        }

        RequireGet(http, $"The path '{path.LastSegment.Identifier}'");
        var request = new ODataRequest<TContext>(http, schema, parser, path, Caller(http), _options, _service.Logger);
        switch (path.LastSegment)
        {
            case EntitySetSegment or KeySegment or NavigationPropertySegment or CountSegment:
                await ReadHandler.ReadAsync(request).ConfigureAwait(false);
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
            CheckWritePath(path, request.Method);
            CheckSegments(path);
            if (path.LastSegment is not MetadataSegment)
            {
                CheckFilterDepth(request, schema);
                if (HttpMethods.IsGet(request.Method))
                {
                    RefuseExpandForms(request);
                }

                ParseQueryOptions(parser);
            }

            return path;
        }
        catch (ODataException e) when (e is not ODataUnrecognizedPathException)
        {
            throw ODataRequestException.BadRequest(e.Message, e);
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
                    throw ODataRequestException.BadRequest($"The $filter is nested deeper than {_options.MaxFilterDepth} levels.");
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
        // The user is taken before the host's callback runs, so the callback cannot change it through HttpContext.User.
        var user = http.User;
        var values = new CallerValues<TContext>();
        _values?.Invoke(http, values);
        return RequestCallers.Create<TContext>(http.RequestServices, _service.Model, user, values.Values, _service.PipelineLogger);
    }
}
