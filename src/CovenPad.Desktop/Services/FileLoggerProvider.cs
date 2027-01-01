using System.IO;
using Microsoft.Extensions.Logging;

namespace CovenPad.Desktop.Services;

/// <summary>Simple file logger writing to %LOCALAPPDATA%\CovenPad\Logs\covenpad.log</summary>
public sealed class FileLoggerProvider : ILoggerProvider
{
    private readonly string _logFile;
    private readonly object _lock = new();

    public FileLoggerProvider(string logFile) => _logFile = logFile;

    public ILogger CreateLogger(string categoryName) => new FileLogger(_logFile, categoryName, _lock);
    public void Dispose() { }

    private sealed class FileLogger : ILogger
    {
        private readonly string _file, _category;
        private readonly object _lock;
        public FileLogger(string file, string category, object lockObj) { _file = file; _category = category; _lock = lockObj; }
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => logLevel >= LogLevel.Information;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (!IsEnabled(logLevel)) return;
            var line = $"{DateTimeOffset.Now:yyyy-MM-dd HH:mm:ss.fff} [{logLevel}] {_category}: {formatter(state, exception)}{Environment.NewLine}";
            if (exception is not null) line += exception + Environment.NewLine;
            lock (_lock)
            {
                try { File.AppendAllText(_file, line); } catch { }
            }
        }
    }
}
