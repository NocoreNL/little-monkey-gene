using Microsoft.Extensions.Logging;

namespace LittleMonkeyGene;

/// <summary>
/// Log messages of Core: of the pipeline, of the operations and of the checks on the model.
/// </summary>
internal static partial class Log
{
    /// <summary>
    /// The category of the logger the in-process API writes to; a protocol adapter passes a logger of its own.
    /// </summary>
    internal const string Category = "LittleMonkeyGene";

    [LoggerMessage(
        EventId = 1,
        Level = LogLevel.Error,
        Message = "After-commit hook {Hook} failed for {Entity}. The write has committed and the response is unchanged.")]
    internal static partial void AfterCommitHookFailed(ILogger logger, Exception exception, string hook, string entity);

    [LoggerMessage(
        EventId = 2,
        Level = LogLevel.Warning,
        Message = "Saving the write to {Entity} failed in the database; it was rolled back and answered as a problem.")]
    internal static partial void SaveFailed(ILogger logger, Exception exception, string entity);

    [LoggerMessage(
        EventId = 3,
        Level = LogLevel.Warning,
        Message = "Operation {Operation}{Binding} of {Context} has no IAuthorize<{Operation}>; it is allowed to every caller the bound type allows.")]
    internal static partial void OperationWithoutAuthorizer(ILogger logger, string operation, string binding, string context);

    [LoggerMessage(
        EventId = 4,
        Level = LogLevel.Error,
        Message = "An after-commit callback of operation {Operation} failed.")]
    internal static partial void AfterCommitCallbackFailed(ILogger logger, Exception exception, string operation);

    [LoggerMessage(
        EventId = 5,
        Level = LogLevel.Debug,
        Message = "An exception after a failed read in function {Operation} was replaced by the read's problem.")]
    internal static partial void FailedReadReplacedException(ILogger logger, Exception exception, string operation);

    [LoggerMessage(
        EventId = 6,
        Level = LogLevel.Information,
        Message = "Hook {Hook} from {Assembly} matches no entity of {Context}; it is not used.")]
    internal static partial void ReferencedHookUnused(ILogger logger, string hook, string assembly, string context);

    [LoggerMessage(
        EventId = 7,
        Level = LogLevel.Warning,
        Message = "Hidden property {Entity}.{Property} of {Context} is required and has no database default: an insert through the API stores the default of its type, or fails for a non-nullable reference type, unless an insert step of {Entity} sets it.")]
    internal static partial void HiddenPropertyWithoutInsertStep(ILogger logger, string entity, string property, string context);

    [LoggerMessage(
        EventId = 8,
        Level = LogLevel.Information,
        Message = "Caller context class {Class} from {Assembly} is for other contexts than {Context}; it is not used.")]
    internal static partial void ReferencedCallerContextUnused(ILogger logger, string @class, string assembly, string context);
}
