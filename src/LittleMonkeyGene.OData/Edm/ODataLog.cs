using Microsoft.Extensions.Logging;

namespace LittleMonkeyGene;

/// <summary>
/// Log messages of the OData adapter.
/// </summary>
internal static partial class ODataLog
{
    [LoggerMessage(EventId = 100, Level = LogLevel.Warning, Message = "OData model of {Context}: {Warning}")]
    internal static partial void ModelWarning(ILogger logger, string context, string warning);

    [LoggerMessage(EventId = 101, Level = LogLevel.Error, Message = "OData request {Method} {Path} failed.")]
    internal static partial void RequestFailed(ILogger logger, Exception exception, string method, string path);

    [LoggerMessage(EventId = 105, Level = LogLevel.Information, Message = "OData of {Context}: expanded collections limited in the database: {Limited} (provider {Provider} {Listed} LateralJoinProviders, LimitNestedCollectionsInDatabase {Option})")]
    internal static partial void NestedCollectionsLimited(ILogger logger, string context, bool limited, string provider, string listed, string option);

    [LoggerMessage(EventId = 103, Level = LogLevel.Warning, Message = "OData insert into {Set} committed as {Location}, but reading it back failed; it was answered with 201 without a body.")]
    internal static partial void ReadBackFailed(ILogger logger, Exception exception, string set, string location);

    [LoggerMessage(EventId = 104, Level = LogLevel.Warning, Message = "OData update of {Set} at {Location} committed, but reading it back failed; answered with 204.")]
    internal static partial void UpdateReadBackFailed(ILogger logger, Exception exception, string set, string location);

    [LoggerMessage(EventId = 106, Level = LogLevel.Error, Message = "The OpenAPI document of {Prefix} could not be built.")]
    internal static partial void OpenApiFailed(ILogger logger, Exception exception, string prefix);
}
