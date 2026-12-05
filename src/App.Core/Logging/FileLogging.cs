using System.Collections.Concurrent;
using System.Globalization;
using System.Text;
using Microsoft.Extensions.Logging;

namespace AutoUpdater.Core.Logging;

/// <summary>One log line, also surfaced on the Activity page.</summary>
public sealed record LogEntry(DateTimeOffset Timestamp, LogLevel Level, string Category, string Message);

/// <summary>Ring buffer of recent (already redacted) log entries for the Activity &amp; Logs page.</summary>
public sealed class InMemoryLogSink
{
    private readonly ConcurrentQueue<LogEntry> entries = new();
    private const int Capacity = 2000;

    public event EventHandler<LogEntry>? EntryAdded;

    public IReadOnlyList<LogEntry> Snapshot() => entries.ToArray();

    public void Add(LogEntry entry)
    {
        entries.Enqueue(entry);
        while (entries.Count > Capacity && entries.TryDequeue(out _))
        {
        }

        EntryAdded?.Invoke(this, entry);
    }
}

/// <summary>
/// Minimal structured file logger: one file per day, size-based rotation, retention limit,
/// and redaction of sensitive data on every line. No third-party dependency.
/// </summary>
public sealed class RotatingFileLoggerProvider : ILoggerProvider
{
    private readonly object gate = new();
    private readonly string directory;
    private readonly string prefix;
    private readonly long maxBytes;
    private readonly int maxFiles;
    private readonly LogLevel minimum;
    private readonly LogRedactor redactor;
    private readonly InMemoryLogSink? sink;

    public RotatingFileLoggerProvider(
        string directory,
        string prefix,
        LogLevel minimum,
        LogRedactor redactor,
        InMemoryLogSink? sink = null,
        long maxBytes = 5 * 1024 * 1024,
        int maxFiles = 10)
    {
        this.directory = directory;
        this.prefix = prefix;
        this.minimum = minimum;
        this.redactor = redactor;
        this.sink = sink;
        this.maxBytes = maxBytes;
        this.maxFiles = maxFiles;
        Directory.CreateDirectory(directory);
    }

    public string CurrentFilePath => Path.Combine(directory, $"{prefix}-{DateTime.Now:yyyyMMdd}.log");

    public ILogger CreateLogger(string categoryName) => new FileLogger(this, categoryName);

    public void Dispose()
    {
    }

    internal void Write(LogLevel level, string category, string message, Exception? exception)
    {
        var text = redactor.Redact(exception is null ? message : $"{message} | {exception.GetType().Name}: {exception.Message}");
        var now = DateTimeOffset.Now;
        var shortCategory = category[(category.LastIndexOf('.') + 1)..];
        var line = string.Create(CultureInfo.InvariantCulture, $"{now:yyyy-MM-dd HH:mm:ss.fff zzz} [{level.ToString()[..3].ToUpperInvariant()}] {shortCategory}: {text}");

        lock (gate)
        {
            try
            {
                var file = CurrentFilePath;
                if (File.Exists(file) && new FileInfo(file).Length > maxBytes)
                {
                    var rolled = Path.Combine(directory, $"{prefix}-{DateTime.Now:yyyyMMdd-HHmmss}.log");
                    File.Move(file, rolled, overwrite: true);
                }

                File.AppendAllText(file, line + Environment.NewLine, Encoding.UTF8);
                EnforceRetention();
            }
            catch (IOException)
            {
                // Logging must never crash the app.
            }
            catch (UnauthorizedAccessException)
            {
            }
        }

        sink?.Add(new LogEntry(now, level, shortCategory, text));
    }

    private void EnforceRetention()
    {
        var files = new DirectoryInfo(directory).GetFiles($"{prefix}-*.log")
            .OrderByDescending(f => f.LastWriteTimeUtc)
            .Skip(maxFiles);
        foreach (var f in files)
        {
            f.Delete();
        }
    }

    private sealed class FileLogger(RotatingFileLoggerProvider owner, string category) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => logLevel >= owner.minimum && logLevel != LogLevel.None;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (IsEnabled(logLevel))
            {
                owner.Write(logLevel, category, formatter(state, exception), exception);
            }
        }
    }
}
