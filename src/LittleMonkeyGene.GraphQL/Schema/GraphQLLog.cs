using Microsoft.Extensions.Logging;

namespace LittleMonkeyGene;

/// <summary>
/// Log messages of the GraphQL adapter.
/// </summary>
internal static partial class GraphQLLog
{
    [LoggerMessage(EventId = 200, Level = LogLevel.Warning, Message = "GraphQL schema: {Warning}")]
    internal static partial void SchemaWarning(ILogger logger, string warning);
}
