using Microsoft.Extensions.Logging;

namespace LittleMonkeyGene.Core.Tests;

/// <summary>
/// Keeps what every logger it creates was given: with the logger's category, the event id, the level, the formatted
/// message and the exception.
/// </summary>
/// <param name="onlyCategory">The one category to keep entries of, or <see langword="null"/> to keep all.</param>
internal sealed class RecordingLoggerProvider(string? onlyCategory = null) : ILoggerProvider
{
    private readonly string? _onlyCategory = onlyCategory;
    private readonly List<LogEntry> _entries = [];

    public IReadOnlyList<LogEntry> Entries
    {
        get
        {
            lock (_entries)
            {
                return [.. _entries];
            }
        }
    }

    public ILogger CreateLogger(string categoryName) => new Logger(this, categoryName);

    public void Dispose()
    {
    }

    internal sealed record LogEntry(string Category, EventId EventId, LogLevel Level, string Message, Exception? Exception);

    private sealed class Logger(RecordingLoggerProvider owner, string category) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull
            => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (owner._onlyCategory is not null && category != owner._onlyCategory)
            {
                return;
            }

            lock (owner._entries)
            {
                owner._entries.Add(new LogEntry(category, eventId, logLevel, formatter(state, exception), exception));
            }
        }
    }
}
