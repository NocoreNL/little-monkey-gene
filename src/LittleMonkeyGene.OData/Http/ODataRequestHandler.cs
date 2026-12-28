using System.Diagnostics.CodeAnalysis;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Extensions;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.OData.Edm;
using Microsoft.OData.UriParser;
using Microsoft.OpenApi;

namespace LittleMonkeyGene;

/// <summary>
/// Serves every request under one OData prefix. It checks the URL length and answers the service document and
/// <c>$openapi</c>; it then parses the path, answers <c>$metadata</c>, refuses a method the path does not answer
/// (<c>405</c>), checks the navigation limit, checks the query-option rules and parses the options, and only then builds
/// the caller from the host's values and dispatches to the handler for the path and the method. It turns failures into
/// OData error payloads: a parse error, an unsupported construct or a request the host's callback refuses is <c>400</c>,
/// a method the path does not support <c>405</c>, a body that is too large <c>413</c>, a body that is not OData JSON
/// <c>415</c>, an unknown path <c>404</c>, anything else <c>500</c>, which is logged.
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

    private readonly ODataService<TContext> _service;
    private readonly string _prefix;
    private readonly Action<HttpContext, CallerValues<TContext>>? _values;
    private readonly ODataOptions _options;

    // The EDM namespace of this endpoint's schema; null for the context's default.
    private readonly string? _namespace;

    // This endpoint's OpenAPI documents, with its own hook; null when it serves none.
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
        _namespace = options.Namespace;
        _openApi = options.OpenApiEnabled
            ? new OpenApiDocumentCache(options.ConfigureOpenApi, e => ODataLog.OpenApiFailed(_service.Logger, e, _prefix))
            : null;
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

    private static void RequireGet(HttpContext http, string what)
    {
        if (!HttpMethods.IsGet(http.Request.Method))
        {
            throw ODataRequestException.MethodNotAllowed(HttpMethods.Get, $"{what} supports GET only.");
        }
    }

    /// <summary>
    /// Picks the handler of a parsed path by its shape and the request's method: an operation, an insert, an update, a
    /// replace, a delete or a read. A method the path or its operation does not answer is refused here (<c>405</c>),
    /// before its query options are checked or parsed and before any caller is built: a function answers <c>GET</c>
    /// only, an action <c>POST</c> only.
    /// </summary>
    private static Func<ODataRequest, Task> Handler(HttpContext http, ParsedRequest parsed)
    {
        var method = http.Request.Method;
        if (parsed.Operation is { } operation)
        {
            if (operation.Edm is IEdmFunction)
            {
                if (!HttpMethods.IsGet(method))
                {
                    throw ODataRequestException.MethodNotAllowed(HttpMethods.Get, $"The function {operation.Entry.Name} answers GET only.");
                }
            }
            else if (!HttpMethods.IsPost(method))
            {
                throw ODataRequestException.MethodNotAllowed(HttpMethods.Post, $"The action {operation.Entry.Name} answers POST only.");
            }

            return request => OperationHandler.HandleAsync(request, operation);
        }

        var write = HttpMethods.IsPatch(method) || HttpMethods.IsPut(method) || HttpMethods.IsDelete(method);
        switch (parsed.Shape)
        {
            case RequestShape.EntitySet when HttpMethods.IsPost(method):
                return InsertHandler.InsertAsync;
            case RequestShape.EntitySet when write:
                throw ODataRequestException.MethodNotAllowed(SetMethods, $"The entity set '{parsed.RootSet!.Identifier}' supports {SetMethods} only.");
            case RequestShape.Entity when HttpMethods.IsPatch(method):
                return request => UpdateHandler.UpdateAsync(request, replace: false);
            case RequestShape.Entity when HttpMethods.IsPut(method):
                return request => UpdateHandler.UpdateAsync(request, replace: true);
            case RequestShape.Entity when HttpMethods.IsDelete(method):
                return DeleteHandler.DeleteAsync;
            case RequestShape.Entity when !HttpMethods.IsGet(method):
                throw ODataRequestException.MethodNotAllowed(KeyMethods, $"An entity of '{parsed.RootSet!.Identifier}' by key supports {KeyMethods} only.");
        }

        RequireGet(http, $"The path '{parsed.Path.LastSegment.Identifier}'");

        // The parser let through only paths that end in an entity set, a key, a navigation, $count or $metadata, and
        // $metadata and operations are answered above: what is left is a read.
        return ReadHandler.ReadAsync;
    }

    /// <summary>
    /// Writes the endpoint's OpenAPI document of the version the request asks for. A document that cannot be built is
    /// answered with <c>500</c>; the cache logs the failure (event 106) once per failed build, and keeps a failed
    /// conversion, so that only a failure of the host's hook is built, and logged, again on the next request.
    /// </summary>
    private static async Task WriteOpenApiAsync(HttpContext http, ODataSchema schema, OpenApiDocumentCache documents)
    {
        // Nothing of the request but the version: the server URL is relative to the document's own URL.
        var document = documents.Get(schema, OpenApiVersion(http.Request));
        if (document is null)
        {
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

    // Logged once, when the schema is first used, so that an operator sees which path expanded collections take; the
    // message names the context, since the adapter's logger category is the same for every context.
    private void LogLimiting(ODataSchema schema)
    {
        if (Interlocked.Exchange(ref _limitingLogged, 1) == 0)
        {
            var limited = NestedCollectionPolicy.LimitsInDatabase(_options.LimitNestedCollectionsInDatabase, _options.LateralJoinProviders, schema.ProviderName);
            var (provider, listed, option) = NestedCollectionPolicy.Describe(_options.LimitNestedCollectionsInDatabase, _options.LateralJoinProviders, schema.ProviderName);
            ODataLog.NestedCollectionsLimited(_service.Logger, typeof(TContext).Name, limited, provider, listed, option);
        }
    }

    private async Task DispatchAsync(HttpContext http)
    {
        var target = http.Request.GetEncodedPathAndQuery();
        if (target.Length > _options.MaxUrlLength)
        {
            throw ODataRequestException.BadRequest($"The URL is longer than {_options.MaxUrlLength} characters.");
        }

        var schema = await _service.GetSchemaAsync(_namespace).ConfigureAwait(false);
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

        // The path first; then the method; then the navigation limit; then the query-option rules; then the options as
        // ODataLib parses them; only then the caller, for which the host's callback runs, so that a refused request
        // never runs the callback. $metadata ignores its options, as the service document and $openapi do.
        var parser = new ODataRequestParser(schema, _options);
        var parsed = parser.ParsePath(http.Request.Method, serviceRoot, http.Request.GetEncodedUrl());
        if (parsed.Shape is RequestShape.Metadata)
        {
            RequireGet(http, "$metadata");
            await ODataDocuments.WriteMetadataAsync(http, schema).ConfigureAwait(false);
            return;
        }

        var handle = Handler(http, parsed);
        ODataPaths.CheckNavigations(parsed.Navigations, _options);
        QueryOptionRules.Check(parsed, http.Request.Method, http.Request.Query);
        parser.ParseOptions(parsed);
        var request = new ODataRequest(http, schema, parsed, Caller(http), _options, _service.Logger);
        await handle(request).ConfigureAwait(false);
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
