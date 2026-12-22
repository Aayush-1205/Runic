using System.Globalization;
using System.IO;
using System.Threading.Channels;
using Microsoft.Extensions.Logging;

namespace Runic.App.Diagnostics;

/// <summary>
/// Zero-dependency async rolling file logger writing to %APPDATA%\Runic\logs\runic.log.
/// Keeps background hook and UI threads non-blocking during disk writes.
/// </summary>
public sealed class RollingFileLoggerProvider : ILoggerProvider
{
    private const long MaxFileBytes = 2 * 1024 * 1024;
    private const int MaxBackupCount = 3;

    private static readonly Lock s_syncWriteGate = new();
    private static readonly string s_defaultLogFilePath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "Runic",
        "logs",
        "runic.log");

    private readonly string _logDirectory;
    private readonly string _logFilePath;
    private readonly LogLevel _minLevel;
    private readonly Channel<string> _channel;
    private readonly Task _writerTask;
    private bool _disposed;

    public RollingFileLoggerProvider(string? logDirectory = null, LogLevel minLevel = LogLevel.Information)
    {
        _logDirectory = string.IsNullOrWhiteSpace(logDirectory)
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Runic", "logs")
            : logDirectory;

        Directory.CreateDirectory(_logDirectory);
        _logFilePath = Path.Combine(_logDirectory, "runic.log");
        _minLevel = minLevel;

        _channel = Channel.CreateUnbounded<string>(new UnboundedChannelOptions
        {
            SingleReader = true,
            SingleWriter = false,
            AllowSynchronousContinuations = false,
        });

        _writerTask = Task.Run(ProcessQueueAsync);
    }

    public ILogger CreateLogger(string categoryName) =>
        new RollingFileLogger(this, categoryName, _minLevel);

    public static void WriteImmediate(string level, string category, string message, Exception? exception = null)
    {
        try
        {
            string? dir = Path.GetDirectoryName(s_defaultLogFilePath);
            if (!string.IsNullOrEmpty(dir))
            {
                Directory.CreateDirectory(dir);
            }

            string timestamp = DateTimeOffset.Now.ToString("yyyy-MM-dd HH:mm:ss.fff", CultureInfo.InvariantCulture);
            string line = $"{timestamp} [{level,-11}] [{category}] {message}";
            if (exception is not null)
            {
                line = $"{line}{Environment.NewLine}{exception}";
            }

            lock (s_syncWriteGate)
            {
                File.AppendAllText(s_defaultLogFilePath, line + Environment.NewLine);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            // Never throw while recording a crash or exit diagnostic.
        }
    }

    internal void Enqueue(string line)
    {
        if (!_disposed)
        {
            _ = _channel.Writer.TryWrite(line);
        }
    }

    private async Task ProcessQueueAsync()
    {
        try
        {
            await foreach (string line in _channel.Reader.ReadAllAsync().ConfigureAwait(false))
            {
                try
                {
                    lock (s_syncWriteGate)
                    {
                        RotateIfNeeded();
                        File.AppendAllText(_logFilePath, line + Environment.NewLine);
                    }
                }
                catch (IOException)
                {
                    // Avoid cascading crashes if the log file is temporarily locked by another reader.
                }
            }
            await Task.CompletedTask.ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // Normal shutdown.
        }
    }

    private void RotateIfNeeded()
    {
        if (!File.Exists(_logFilePath))
        {
            return;
        }

        FileInfo info = new(_logFilePath);
        if (info.Length < MaxFileBytes)
        {
            return;
        }

        for (int i = MaxBackupCount; i >= 1; i--)
        {
            string source = i == 1 ? _logFilePath : $"{_logFilePath}.{i - 1}";
            string dest = $"{_logFilePath}.{i}";

            if (!File.Exists(source))
            {
                continue;
            }

            if (File.Exists(dest))
            {
                File.Delete(dest);
            }

            File.Move(source, dest);
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _channel.Writer.TryComplete();

        try
        {
            _ = _writerTask.Wait(TimeSpan.FromSeconds(2));
        }
        catch (AggregateException)
        {
            // Ignore shutdown drain exceptions.
        }
    }

    private sealed class RollingFileLogger(
        RollingFileLoggerProvider owner,
        string categoryName,
        LogLevel minLevel) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => logLevel != LogLevel.None && logLevel >= minLevel;

        public void Log<TState>(
            LogLevel logLevel,
            EventId eventId,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            if (!IsEnabled(logLevel))
            {
                return;
            }

            string message = formatter(state, exception);
            string timestamp = DateTimeOffset.Now.ToString("yyyy-MM-dd HH:mm:ss.fff", CultureInfo.InvariantCulture);
            string line = $"{timestamp} [{logLevel,-11}] [{categoryName}] {message}";

            if (exception is not null)
            {
                line = $"{line}{Environment.NewLine}{exception}";
            }

            owner.Enqueue(line);
        }
    }
}
