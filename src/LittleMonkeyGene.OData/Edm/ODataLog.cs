using Microsoft.Extensions.Logging;

namespace LittleMonkeyGene;

/// <summary>
/// Log messages of the OData adapter.
/// </summary>
internal static partial class ODataLog
{
    [LoggerMessage(EventId = 100, Level = LogLevel.Warning, Message = "OData model: {Warning}")]
    internal static partial void ModelWarning(ILogger logger, string warning);

    [LoggerMessage(EventId = 101, Level = LogLevel.Error, Message = "OData request {Method} {Path} failed.")]
    internal static partial void RequestFailed(ILogger logger, Exception exception, string method, string path);
}
