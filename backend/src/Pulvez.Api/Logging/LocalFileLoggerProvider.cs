using System.Text;
using Microsoft.Extensions.Logging;

namespace Pulvez.Api.Logging;

public sealed class LocalFileLoggerProvider(string logDirectory) : ILoggerProvider
{
    private readonly object _sync = new();
    private StreamWriter? _writer;
    private string? _activeFilePath;
    private bool _disposed;

    public ILogger CreateLogger(string categoryName) => new LocalFileLogger(categoryName, this);

    public void Dispose()
    {
        lock (_sync)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            _writer?.Dispose();
            _writer = null;
        }
    }

    private void Write(string categoryName, LogLevel level, EventId eventId, string message, Exception? exception)
    {
        lock (_sync)
        {
            if (_disposed)
            {
                return;
            }

            try
            {
                var filePath = Path.Combine(logDirectory, $"pulvez-{DateTime.Now:yyyyMMdd}.log");
                var writer = _writer;
                if (writer is null ||
                    !string.Equals(filePath, _activeFilePath, StringComparison.OrdinalIgnoreCase))
                {
                    writer?.Dispose();
                    Directory.CreateDirectory(logDirectory);
                    writer = new StreamWriter(
                        new FileStream(filePath, FileMode.Append, FileAccess.Write, FileShare.ReadWrite),
                        new UTF8Encoding(encoderShouldEmitUTF8Identifier: false))
                    {
                        AutoFlush = true,
                    };
                    _writer = writer;
                    _activeFilePath = filePath;
                }

                writer.WriteLine(
                    $"{DateTimeOffset.Now:O} [{level}] {categoryName} (EventId: {eventId.Id}) {message}");
                if (exception is not null)
                {
                    writer.WriteLine(exception);
                }
            }
            catch (Exception writeException) when (
                writeException is IOException or UnauthorizedAccessException)
            {
                Console.Error.WriteLine(
                    $"Pulvez could not write its log file under '{logDirectory}': {writeException.Message}");
            }
        }
    }

    private sealed class LocalFileLogger(string categoryName, LocalFileLoggerProvider provider) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => logLevel >= LogLevel.Warning && logLevel != LogLevel.None;

        public void Log<TState>(
            LogLevel logLevel,
            EventId eventId,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            if (IsEnabled(logLevel))
            {
                provider.Write(categoryName, logLevel, eventId, formatter(state, exception), exception);
            }
        }
    }
}
