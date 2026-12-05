using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.OData;

namespace LittleMonkeyGene;

/// <summary>
/// Writes OData error payloads, <c>{"error": {"code", "message", "details"}}</c>, with the asynchronous writer.
/// </summary>
internal static class ODataErrors
{
    /// <summary>
    /// Writes an error.
    /// </summary>
    /// <param name="http">The request; its response must not have started.</param>
    /// <param name="status">The status code.</param>
    /// <param name="code">The error code.</param>
    /// <param name="message">A message that is safe to show to the client.</param>
    /// <returns>A task that completes when the error is written.</returns>
    internal static Task WriteAsync(HttpContext http, int status, string code, string message)
        => WriteAsync(http, status, new ODataError { Code = code, Message = message });

    /// <summary>
    /// Writes the problem that stopped an operation: <c>403</c>, <c>404</c>, <c>400</c>, <c>409</c> or <c>412</c> by its kind.
    /// A denial for a user who is not authenticated becomes a challenge of the host's default scheme, when it has
    /// one, so that the client is asked to log in (usually <c>401</c>).
    /// </summary>
    /// <param name="http">The request; its response must not have started.</param>
    /// <param name="problem">The problem.</param>
    /// <returns>A task that completes when the response is written.</returns>
    internal static async Task WriteProblemAsync(HttpContext http, Problem problem)
    {
        ArgumentNullException.ThrowIfNull(http);
        ArgumentNullException.ThrowIfNull(problem);
        if (problem.Kind == ProblemKind.Forbidden
            && http.User.Identity?.IsAuthenticated != true
            && http.RequestServices.GetService<IAuthenticationSchemeProvider>() is { } schemes
            && await schemes.GetDefaultChallengeSchemeAsync().ConfigureAwait(false) is not null)
        {
            await http.ChallengeAsync().ConfigureAwait(false);
            return;
        }

        var (status, code) = problem.Kind switch
        {
            ProblemKind.Forbidden => (StatusCodes.Status403Forbidden, "Forbidden"),
            ProblemKind.NotFound => (StatusCodes.Status404NotFound, "NotFound"),
            ProblemKind.Conflict => (StatusCodes.Status409Conflict, "Conflict"),
            ProblemKind.PreconditionFailed => (StatusCodes.Status412PreconditionFailed, "PreconditionFailed"),
            _ => (StatusCodes.Status400BadRequest, "BadRequest"),
        };
        var error = new ODataError { Code = code, Message = problem.Message };
        if (problem.Details is { Count: > 0 } details)
        {
            error.Details = [.. details.SelectMany(d => d.Value.Select(m => new ODataErrorDetail { Code = code, Target = d.Key, Message = m }))];
        }

        await WriteAsync(http, status, error).ConfigureAwait(false);
    }

    private static async Task WriteAsync(HttpContext http, int status, ODataError error)
    {
        ArgumentNullException.ThrowIfNull(http);
        http.Response.StatusCode = status;
        var settings = new ODataMessageWriterSettings { EnableMessageStreamDisposal = false, Version = ODataVersion.V4 };
        settings.SetContentType(ODataFormat.Json);
        var writer = new ODataMessageWriter(new ODataHttpResponseMessage(http.Response), settings);
        await using (writer.ConfigureAwait(false))
        {
            await writer.WriteErrorAsync(error, includeDebugInformation: false).ConfigureAwait(false);
        }
    }
}
