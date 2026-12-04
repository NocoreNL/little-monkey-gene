using Microsoft.Extensions.Logging;

namespace LittleMonkeyGene;

/// <summary>
/// Log messages of the OData adapter.
/// </summary>
internal static partial class ODataLog
{
    [LoggerMessage(EventId = 100, Level = LogLevel.Warning, Message = "OData model: {Warning}")]
    internal static partial void ModelWarning(ILogger logger, string warning);
}
