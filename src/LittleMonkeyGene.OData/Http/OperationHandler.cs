using System.Diagnostics.CodeAnalysis;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.OData.Edm;
using Microsoft.OData.UriParser;

namespace LittleMonkeyGene;

/// <summary>
/// Serves a path that ends in a function or an action: checks the method (<c>GET</c> for a function, <c>POST</c> for an
/// action), reads the arguments, invokes the operation through the request's caller, and answers its result or the
/// problem that stopped it.
/// </summary>
internal static class OperationHandler
{
    /// <summary>
    /// Serves one operation request.
    /// </summary>
    /// <typeparam name="TContext">The database context whose entities the API exposes.</typeparam>
    /// <param name="request">The request, whose path ends in the operation's segment, or in it and <c>$count</c>.</param>
    /// <param name="operation">The operation the segment resolved to.</param>
    /// <param name="cancellationToken">Signals cancellation of the request.</param>
    /// <returns>A task that completes when the response is written.</returns>
    /// <exception cref="ODataRequestException">The method does not suit the operation (<c>405</c>), or an argument is
    /// missing or not valid (<c>400</c>).</exception>
    internal static async Task HandleAsync<[DynamicallyAccessedMembers(Trimming.ContextMembers)] TContext>(
        ODataRequest<TContext> request,
        ODataOperation operation,
        CancellationToken cancellationToken)
        where TContext : DbContext
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(operation);
        var http = request.Http;
        if (operation.Edm is IEdmFunction)
        {
            if (!HttpMethods.IsGet(http.Request.Method))
            {
                throw ODataRequestException.MethodNotAllowed(HttpMethods.Get, $"The function {operation.Entry.Name} answers GET only.");
            }
        }
        else if (!HttpMethods.IsPost(http.Request.Method))
        {
            throw ODataRequestException.MethodNotAllowed(HttpMethods.Post, $"The action {operation.Entry.Name} answers POST only.");
        }

        if (operation.Edm is not IEdmFunction || operation.Core.Binding != BindingKind.Unbound || operation.Core.Shape != ResultShape.Value
            || operation.Edm.ReturnType is not { } returnType || !(returnType.IsPrimitive() || returnType.IsEnum()))
        {
            // Actions, bound operations, and results other than a primitive or enum value are not served yet.
            throw new NotSupportedException($"The operation {operation.Entry.Name} cannot be served yet.");
        }

        var segment = request.Path.LastOrDefault(s => s is OperationSegment or OperationImportSegment)
            ?? throw new InvalidOperationException($"The path '{http.Request.Path}' has no operation segment.");
        var args = OperationArguments.CreateArgs(operation, OperationArguments.FromUrl(operation, segment, request.Parser));
        var result = await ((IApiCaller)request.Caller).InvokeAsync(new OperationCall(operation.Core, args), cancellationToken).ConfigureAwait(false);
        if (result.Problem is { } problem)
        {
            await ODataErrors.WriteProblemAsync(http, problem).ConfigureAwait(false);
            return;
        }

        if (result.Value.Value is not { } value)
        {
            // A single value that is null has no representation: OData answers it with 204.
            ODataHeaders.SetVersion(http.Response);
            http.Response.StatusCode = StatusCodes.Status204NoContent;
            return;
        }

        await ResourceWriter.WriteValueAsync(http, request.Schema, request.ParsedUri(), value).ConfigureAwait(false);
    }
}
