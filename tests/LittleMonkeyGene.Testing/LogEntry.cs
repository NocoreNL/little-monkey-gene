using Microsoft.Extensions.Logging;

namespace LittleMonkeyGene.Testing;

/// <summary>
/// One entry a <see cref="LogCollector"/> recorded.
/// </summary>
/// <param name="Category">The logger category.</param>
/// <param name="Level">The log level.</param>
/// <param name="Message">The formatted message.</param>
/// <param name="Exception">The logged exception, if any.</param>
/// <param name="EventId">The event id.</param>
public sealed record LogEntry(string Category, LogLevel Level, string Message, Exception? Exception, EventId EventId = default);
