using System.Collections.Concurrent;
using Microsoft.Extensions.Logging;

namespace Weesite.Web.Tests;

/// <summary>
/// Keeps every log line the app writes, as "category level: message" (and the exception, when
/// there is one), and each scope's state as "category scope: state", for checking what is logged
/// and that no line holds an address (T-0216: one copy).
/// </summary>
internal sealed class LogLines : ILoggerProvider
{
    /// <summary>Gets the lines.</summary>
    public ConcurrentQueue<string> Lines { get; } = new();

    /// <inheritdoc />
    public ILogger CreateLogger(string categoryName) => new Logger(this, categoryName);

    /// <inheritdoc />
    public void Dispose()
    {
    }

    private sealed class Logger(LogLines owner, string category) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull
        {
            owner.Lines.Enqueue($"{category} scope: {state}");
            return null;
        }

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            owner.Lines.Enqueue($"{category} {logLevel}: {formatter(state, exception)}{(exception is null ? "" : " " + exception)}");
    }
}
