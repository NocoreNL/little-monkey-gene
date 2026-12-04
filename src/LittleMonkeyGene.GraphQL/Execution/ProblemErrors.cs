using System.Security.Claims;
using HotChocolate;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Path = HotChocolate.Path;

namespace LittleMonkeyGene;

/// <summary>
/// Turns what stopped an operation into the GraphQL error of the field that ran it, with an <c>extensions.code</c>:
/// a problem a hook reported keeps its message; an argument the adapter refuses is <c>INVALID_ARGUMENT</c> with its
/// message; anything else is a server fault, logged and answered as <c>INTERNAL</c> without detail.
/// </summary>
internal static class ProblemErrors
{
    /// <summary>
    /// The message of a <c>CONFLICT</c> for a write the database refused, which carries no database text.
    /// </summary>
    internal const string ConflictMessage = "The item conflicts with an existing one.";

    /// <summary>
    /// The extension of an error that lists the per-property messages of its problem.
    /// </summary>
    internal const string Details = "details";

    private const string Target = "target";
    private const string Message = "message";

    /// <summary>
    /// Gives the error of a problem: <c>AUTH_NOT_AUTHENTICATED</c> or <c>AUTH_NOT_AUTHORIZED</c> for a denial,
    /// depending on whether the user is authenticated, <c>NOT_FOUND</c>, <c>INVALID</c> or <c>CONFLICT</c>. When the
    /// problem has per-property messages, the error's <c>details</c> extension lists them, each with its <c>target</c>
    /// property and its <c>message</c>, as the OData adapter does.
    /// </summary>
    /// <param name="problem">The problem.</param>
    /// <param name="user">The request's user.</param>
    /// <param name="path">The path of the field that failed.</param>
    /// <returns>The error, with the problem's message.</returns>
    internal static IError ToError(Problem problem, ClaimsPrincipal user, Path path)
    {
        ArgumentNullException.ThrowIfNull(problem);
        ArgumentNullException.ThrowIfNull(user);
        ArgumentNullException.ThrowIfNull(path);
        var code = problem.Kind switch
        {
            ProblemKind.Forbidden when user.Identity?.IsAuthenticated != true => GraphQLErrorCodes.NotAuthenticated,
            ProblemKind.Forbidden => GraphQLErrorCodes.NotAuthorized,
            ProblemKind.NotFound => GraphQLErrorCodes.NotFound,
            ProblemKind.Conflict => GraphQLErrorCodes.Conflict,
            _ => GraphQLErrorCodes.Invalid,
        };
        var error = ErrorBuilder.New().SetMessage(problem.Message).SetCode(code).SetPath(path);
        if (problem.Details is { Count: > 0 } details)
        {
            // What the OData adapter writes as its error's details: one entry per message, with the property it targets.
            error.SetExtension(
                Details,
                details.SelectMany(d => d.Value.Select(m => new Dictionary<string, object?> { [Target] = d.Key, [Message] = m })).ToList());
        }

        return error.Build();
    }

    /// <summary>
    /// Gives the error of an exception: <c>INVALID_ARGUMENT</c> with the message of a
    /// <see cref="GraphQLBadRequestException"/>; <c>CONFLICT</c> with <see cref="ConflictMessage"/> for a
    /// <see cref="DbUpdateException"/> other than a concurrency failure; otherwise <c>INTERNAL</c>, logged, without
    /// detail (a missing caller value, a guard refusal of a lambda the adapter built, an EF translation failure).
    /// </summary>
    /// <param name="exception">The exception.</param>
    /// <param name="path">The path of the field that failed.</param>
    /// <param name="logger">Receives the server faults.</param>
    /// <returns>The error.</returns>
    internal static IError FromException(Exception exception, Path path, ILogger logger)
    {
        ArgumentNullException.ThrowIfNull(exception);
        ArgumentNullException.ThrowIfNull(path);
        ArgumentNullException.ThrowIfNull(logger);
        switch (exception)
        {
            case GraphQLBadRequestException argument:
                return ErrorBuilder.New().SetMessage(argument.Message).SetCode(GraphQLErrorCodes.InvalidArgument).SetPath(path).Build();
            case DbUpdateException when exception is not DbUpdateConcurrencyException:
                // The database's text names tables and constraints; the client gets a fixed message.
                GraphQLLog.WriteConflict(logger, exception, path.Print());
                return ErrorBuilder.New().SetMessage(ConflictMessage).SetCode(GraphQLErrorCodes.Conflict).SetPath(path).Build();
            default:
                GraphQLLog.FieldFailed(logger, exception, path.Print());
                return ErrorBuilder.FromError(GraphQLRequestState.Internal()).SetPath(path).Build();
        }
    }
}
