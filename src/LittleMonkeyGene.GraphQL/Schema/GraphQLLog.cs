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

    [LoggerMessage(EventId = 203, Level = LogLevel.Error, Message = "GraphQL field {Path} failed")]
    internal static partial void FieldFailed(ILogger logger, Exception exception, string path);

    [LoggerMessage(EventId = 205, Level = LogLevel.Information, Message = "GraphQL schema: nested lists limited in the database: {Limited} (provider {Provider}, LimitNestedCollectionsInDatabase {Option})")]
    internal static partial void NestedListLimit(ILogger logger, bool limited, string provider, string option);

    [LoggerMessage(EventId = 204, Level = LogLevel.Information, Message = "GraphQL field {Path}: the database refused the write as a conflict")]
    internal static partial void WriteConflict(ILogger logger, Exception exception, string path);
}
