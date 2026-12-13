using System.Collections.Concurrent;
using Microsoft.Extensions.Logging;

namespace FluentCMS.Admin.ApiTests;

// The id and level of each line logged.
internal sealed class LogCapture : ILoggerProvider
{
    public ConcurrentQueue<(int Id, LogLevel Level)> Entries { get; } = new();

    public ILogger CreateLogger(string categoryName) => new Logger(this);

    public void Dispose()
    {
    }

    private sealed class Logger(LogCapture capture) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            capture.Entries.Enqueue((eventId.Id, logLevel));
    }
}
