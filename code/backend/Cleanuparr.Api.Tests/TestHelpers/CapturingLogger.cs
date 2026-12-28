using System.Collections.Concurrent;
using Microsoft.Extensions.Logging;

namespace Cleanuparr.Api.Tests.TestHelpers;

public sealed class CapturingLogger : ILogger
{
    private readonly string _categoryName;
    private readonly ConcurrentQueue<string> _entries;

    public CapturingLogger(string categoryName, ConcurrentQueue<string> entries)
    {
        _categoryName = categoryName;
        _entries = entries;
    }

    public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

    public bool IsEnabled(LogLevel logLevel) => true;

    public void Log<TState>(
        LogLevel logLevel,
        EventId eventId,
        TState state,
        Exception? exception,
        Func<TState, Exception?, string> formatter)
    {
        string message = formatter(state, exception);
        if (exception is not null)
        {
            message = $"{message} {exception}";
        }

        _entries.Enqueue($"[{logLevel}] {_categoryName}: {message}");
    }
}
