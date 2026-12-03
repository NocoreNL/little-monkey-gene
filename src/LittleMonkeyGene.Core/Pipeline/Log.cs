using Microsoft.Extensions.Logging;

namespace LittleMonkeyGene;

/// <summary>
/// Log messages of the pipeline.
/// </summary>
internal static partial class Log
{
    [LoggerMessage(
        EventId = 1,
        Level = LogLevel.Error,
        Message = "After-commit hook {Hook} failed for {Entity}. The write has committed and the response is unchanged.")]
    internal static partial void AfterCommitHookFailed(ILogger logger, Exception exception, string hook, string entity);
}
