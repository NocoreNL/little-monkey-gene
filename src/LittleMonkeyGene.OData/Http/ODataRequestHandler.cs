using System.Diagnostics.CodeAnalysis;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Extensions;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.OData;
using Microsoft.OData.Edm;
using Microsoft.OData.UriParser;
using Microsoft.OpenApi;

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

    // The path of the OpenAPI document, which is not an OData segment, and its version parameter.
    private const string OpenApiPath = "$openapi";
    private const string OpenApiVersionParameter = "version";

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

    // This endpoint's OpenAPI documents, with its own server URL and hook; null when it serves none.
    private readonly OpenApiDocumentCache? _openApi;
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
        _openApi = options.OpenApiEnabled ? new OpenApiDocumentCache(options.ConfigureOpenApi) : null;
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

    /// <summary>
    /// Reads the OpenAPI version a request asks for: <c>3.1</c>, the default, or <c>3.0</c>.
    /// </summary>
    private static OpenApiSpecVersion OpenApiVersion(HttpRequest request)
    {
        var values = request.Query[OpenApiVersionParameter];
        return values.Count == 0
            ? OpenApiSpecVersion.OpenApi3_1
            : values.ToString() switch
            {
                "3.1" => OpenApiSpecVersion.OpenApi3_1,
                "3.0" => OpenApiSpecVersion.OpenApi3_0,
                var other => throw ODataRequestException.BadRequest($"The OpenAPI version '{other}' is not supported; use 3.1 or 3.0."),
            };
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
    /// Refuses a path that starts at a nested-only entity set, whatever follows it and whatever the method: the set is
    /// in the model only as the target of navigations, so it is answered as ODataLib answers a set it does not know.
    /// </summary>
    private static void RefuseNestedOnlyRoot(HttpRequest request, ODataPath path, ODataSchema schema, Uri serviceRoot)
    {
        if (path.FirstSegment is EntitySetSegment { EntitySet: { } set } && schema.IsNestedOnly(set))
        {
            throw UnknownSegment(request, serviceRoot, set);
        }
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
    /// Parses the path. ODataLib refuses most segments after an operation itself, as a malformed URI or an unknown
    /// segment; when the path parses up to an operation and no further, the answer is the operation's <c>404</c>. A
    /// refused path that starts at a nested-only set is answered as one that starts at an unknown set, whatever else
    /// is wrong with it.
    /// </summary>
    private static ODataPath ParsePath(HttpRequest request, ODataSchema schema, ODataUriParser parser)
    {
        try
        {
            return parser.ParsePath();
        }
        catch (ODataException) when (NestedOnlyStart(request, schema, parser.ServiceRoot) is { } set)
        {
            throw UnknownSegment(request, parser.ServiceRoot, set);
        }
        catch (ODataException) when (FollowedOperation(request, schema, parser.ServiceRoot) is { } name)
        {
            throw ODataRequestException.NotFound($"Nothing can follow the operation {name} in the path.");
        }
    }

    /// <summary>
    /// Gives the nested-only set a refused path starts at, by parsing its first segment alone; otherwise
    /// <see langword="null"/>. Without nested-only sets the path is not parsed again.
    /// </summary>
    private static IEdmEntitySet? NestedOnlyStart(HttpRequest request, ODataSchema schema, Uri serviceRoot)
    {
        if (!schema.HasNestedOnlySets || RelativeSegments(request, serviceRoot) is not { } relative)
        {
            return null;
        }

        try
        {
            var start = new Uri(serviceRoot.AbsoluteUri + relative.Segments[0]);
            var path = new ODataUriParser(schema.Model, serviceRoot, start) { Resolver = new OperationUriResolver() }.ParsePath();
            return path.FirstSegment is EntitySetSegment { EntitySet: { } set } && schema.IsNestedOnly(set) ? set : null;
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
    private static string? FollowedOperation(HttpRequest request, ODataSchema schema, Uri serviceRoot)
    {
        if (RelativeSegments(request, serviceRoot) is not var (segments, query)
            || OperationPrefix.Length(segments, schema.IsOperationName) is not { } count)
        {
            return null;
        }

        var start = new Uri(serviceRoot.AbsoluteUri + string.Join('/', segments.Take(count)) + query);
        try
        {
            var path = new ODataUriParser(schema.Model, serviceRoot, start) { Resolver = new OperationUriResolver() }.ParsePath();
            return Operation(path.LastSegment)?.Name;
        }
        catch (ODataException)
        {
            return null;
        }
    }

    /// <summary>
    /// Splits the request's path, relative to the service root, into its segments, and gives its query string with
    /// its <c>?</c>, or an empty string; <see langword="null"/> when the URL is not under the service root.
    /// </summary>
    private static (List<string> Segments, string Query)? RelativeSegments(HttpRequest request, Uri serviceRoot)
    {
        var url = request.GetEncodedUrl();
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
    private static ODataUnrecognizedPathException UnknownSegment(HttpRequest request, Uri serviceRoot, IEdmEntitySet set)
    {
        var typed = set.Name;
        if (RelativeSegments(request, serviceRoot) is { } relative)
        {
            var first = Uri.UnescapeDataString(relative.Segments[0]);
            var open = first.IndexOf('(', StringComparison.Ordinal);
            typed = open < 0 ? first : first[..open];
        }

        return new($"Resource not found for the segment '{typed}'.");
    }

    // Logged once, when the schema is first used, so that an operator sees which path expanded collections take.
    private void LogLimiting(ODataSchema schema)
    {
        if (Interlocked.Exchange(ref _limitingLogged, 1) == 0)
        {
            var limited = ExpandTranslator.LimitsInDatabase(_options, schema.ProviderName);
            var listed = ExpandTranslator.IsLateralJoinProvider(_options, schema.ProviderName) ? "is in" : "is not in";
            var option = _options.LimitNestedCollectionsInDatabase?.ToString() ?? "default";
            ODataLog.NestedCollectionsLimited(_service.Logger, limited, schema.ProviderName ?? "unknown", listed, option);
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
        var routePath = http.GetRouteValue(PathRouteValue) as string;
        if (string.IsNullOrEmpty(routePath))
        {
            RequireGet(http, "The service document");
            await ODataDocuments.WriteServiceDocumentAsync(http, schema, serviceRoot).ConfigureAwait(false);
            return;
        }

        // Answered before ODataLib parses the path, as it is not an OData segment; no caller is built, as no operation
        // runs. Only the whole path matches, so $openapi/x and Products/$openapi are ODataLib's to answer.
        if (_openApi is not null && string.Equals(routePath, OpenApiPath, StringComparison.Ordinal))
        {
            RequireGet(http, OpenApiPath);
            await WriteOpenApiAsync(http, schema, _openApi).ConfigureAwait(false);
            return;
        }

        var parser = new ODataUriParser(schema.Model, serviceRoot, new Uri(http.Request.GetEncodedUrl()))
        {
            // Operations resolve by their name alone and qualified, as Core.DefaultNamespace announces; names and
            // option names still match case-insensitively when no exact match exists, as with the default resolver.
            Resolver = new OperationUriResolver(),
        };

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

        if (OperationSegment(path) is { } operationSegment)
        {
            var operation = (operationSegment is OperationImportSegment import
                    ? schema.FindOperation(import.OperationImports.First())
                    : schema.FindOperation(Operation(operationSegment)!))
                ?? throw new InvalidOperationException($"The operation segment '{operationSegment.Identifier}' has no descriptor.");
            var operationRequest = new ODataRequest<TContext>(http, schema, parser, path, Caller(http), _options, _service.Logger);
            await OperationHandler.HandleAsync(operationRequest, operation, http.RequestAborted).ConfigureAwait(false);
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

    /// <summary>
    /// Writes the endpoint's OpenAPI document of the version the request asks for. A document that cannot be built,
    /// such as when the host's hook throws, is logged and answered with <c>500</c>; nothing is kept, so the next
    /// request builds it again.
    /// </summary>
    private async Task WriteOpenApiAsync(HttpContext http, ODataSchema schema, OpenApiDocumentCache documents)
    {
        var version = OpenApiVersion(http.Request);

        // Relative and from the configured prefix: the request's host, scheme and path casing are not in the document.
        var server = http.Request.PathBase.Add(new PathString("/" + _prefix + "/")).ToUriComponent();
        byte[] document;
        try
        {
            document = documents.Get(schema, version, server);
        }
        catch (Exception e)
        {
            ODataLog.OpenApiFailed(_service.Logger, e, _prefix);
            await WriteErrorAsync(
                http,
                StatusCodes.Status500InternalServerError,
                "InternalServerError",
                "The server could not process the request.").ConfigureAwait(false);
            return;
        }

        http.Response.ContentType = "application/json";
        http.Response.ContentLength = document.Length;
        await http.Response.Body.WriteAsync(document, http.RequestAborted).ConfigureAwait(false);
    }

    private ODataPath Parse(HttpRequest request, ODataSchema schema, ODataUriParser parser)
    {
        // An unknown path stays ODataUnrecognizedPathException (404); every other parse error names the problem (400).
        try
        {
            var path = ParsePath(request, schema, parser);
            RefuseNestedOnlyRoot(request, path, schema, parser.ServiceRoot);
            CheckWritePath(path, request.Method);
            CheckSegments(path);
            if (path.LastSegment is not MetadataSegment)
            {
                // Before the options are parsed, so that one a function's result does not take is refused in its own
                // words; a method the operation does not answer is left to its 405.
                if (HttpMethods.IsGet(request.Method) && OperationSegment(path) is { } operation)
                {
                    OperationHandler.CheckOptions(request, Operation(operation)!, path.LastSegment is CountSegment);
                }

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
