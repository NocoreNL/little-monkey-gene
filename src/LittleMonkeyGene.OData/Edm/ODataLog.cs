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

    [LoggerMessage(EventId = 102, Level = LogLevel.Warning, Message = "OData insert into {Set} conflicted with the database and was answered with 409.")]
    internal static partial void InsertConflict(ILogger logger, Exception exception, string set);

    [LoggerMessage(EventId = 103, Level = LogLevel.Warning, Message = "OData insert into {Set} committed as {Location}, but reading it back failed; it was answered with 201 without a body.")]
    internal static partial void ReadBackFailed(ILogger logger, Exception exception, string set, string location);
}
