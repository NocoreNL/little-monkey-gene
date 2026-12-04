using Microsoft.Extensions.Logging;

namespace LittleMonkeyGene;

/// <summary>
/// Log messages of the GraphQL adapter.
/// </summary>
internal static partial class GraphQLLog
{
    [LoggerMessage(EventId = 200, Level = LogLevel.Warning, Message = "GraphQL schema: {Warning}")]
    internal static partial void SchemaWarning(ILogger logger, string warning);

    [LoggerMessage(EventId = 201, Level = LogLevel.Error, Message = "GraphQL request {Method} {Path}: the caller values callback failed")]
    internal static partial void CallerValuesFailed(ILogger logger, Exception exception, string method, string path);

    [LoggerMessage(EventId = 202, Level = LogLevel.Error, Message = "GraphQL request {Method} {Path}: the caller context classes could not be applied")]
    internal static partial void CallerEntryFailed(ILogger logger, Exception exception, string method, string path);
}
