using Microsoft.Extensions.Logging;

namespace LittleMonkeyGene;

/// <summary>
/// Log messages of the GraphQL adapter.
/// </summary>
internal static partial class GraphQLLog
{
    [LoggerMessage(EventId = 200, Level = LogLevel.Warning, Message = "GraphQL schema of {Context}: {Warning}")]
    internal static partial void SchemaWarning(ILogger logger, string context, string warning);

    [LoggerMessage(EventId = 201, Level = LogLevel.Error, Message = "GraphQL request {Method} {Path}: the caller values callback failed")]
    internal static partial void CallerValuesFailed(ILogger logger, Exception exception, string method, string path);

    [LoggerMessage(EventId = 202, Level = LogLevel.Error, Message = "GraphQL request {Method} {Path}: the caller context classes could not be applied")]
    internal static partial void CallerEntryFailed(ILogger logger, Exception exception, string method, string path);

    [LoggerMessage(EventId = 203, Level = LogLevel.Error, Message = "GraphQL field {Path} failed")]
    internal static partial void FieldFailed(ILogger logger, Exception exception, string path);

    [LoggerMessage(EventId = 205, Level = LogLevel.Information, Message = "GraphQL schema of {Context}: nested lists limited in the database: {Limited} (provider {Provider} {Listed} LateralJoinProviders, LimitNestedCollectionsInDatabase {Option})")]
    internal static partial void NestedListLimit(ILogger logger, string context, bool limited, string provider, string listed, string option);
}
