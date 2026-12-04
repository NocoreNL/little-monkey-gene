using Microsoft.Extensions.Logging;

namespace LittleMonkeyGene;

/// <summary>
/// Log messages of the pipeline.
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
}
