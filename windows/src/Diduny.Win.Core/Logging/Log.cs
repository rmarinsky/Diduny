using System.Collections.Concurrent;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text;

namespace Diduny.Win.Core.Logging;

/// <summary>
/// The Windows counterpart of the Mac <c>Log.&lt;category&gt;</c> (os.Logger). Privacy rules (CLAUDE.md, AGENTS.md):
/// every interpolated string or object is written as <c>&lt;private&gt;</c>. Numbers, booleans, enums, durations
/// and GUIDs are written as they are. Wrap IDs, engine names, status codes and error codes in
/// <see cref="Public{T}(T)"/> to write them. Text, file names, device names, URLs and exception messages
/// stay private; use <see cref="Error(Exception)"/> for the type and HResult only.
/// </summary>
public static class Log
{
    public static readonly Logger App = new("app");
    public static readonly Logger Input = new("input");
    public static readonly Logger Audio = new("audio");
    public static readonly Logger Clipboard = new("clipboard");
    public static readonly Logger Network = new("network");
    public static readonly Logger Transcription = new("transcription");
    public static readonly Logger Update = new("update");
    public static readonly Logger Ui = new("ui");
    public static readonly Logger Typing = new("typing");

    private static readonly ConcurrentBag<ILogSink> Sinks = [];

    public static PublicValue Public<T>(T value) => new(Convert.ToString(value, CultureInfo.InvariantCulture) ?? string.Empty);

    /// <summary>Error domain and code only: the exception type and HResult. Never the message.</summary>
    public static PublicValue Error(Exception exception) =>
        new($"{exception.GetType().Name}(0x{exception.HResult:X8})");

    public static void AddSink(ILogSink sink) => Sinks.Add(sink);

    internal static void Write(string category, LogLevel level, string message)
    {
        foreach (var sink in Sinks)
        {
            try
            {
                sink.Write(DateTimeOffset.Now, category, level, message);
            }
            catch (IOException)
            {
                // A log write must never break the app.
            }
        }
    }

    internal static void ClearSinksForTests() => Sinks.Clear();
}

public enum LogLevel
{
    Debug,
    Info,
    Warning,
    Error,
}

public readonly record struct PublicValue(string Text)
{
    public override string ToString() => Text;
}

public interface ILogSink
{
    void Write(DateTimeOffset time, string category, LogLevel level, string message);
}

public sealed class Logger(string category)
{
    public string Category { get; } = category;

    public void Debug([InterpolatedStringHandlerArgument("")] ref PrivacyInterpolatedStringHandler message) =>
        Log.Write(Category, LogLevel.Debug, message.ToStringAndClear());

    public void Info([InterpolatedStringHandlerArgument("")] ref PrivacyInterpolatedStringHandler message) =>
        Log.Write(Category, LogLevel.Info, message.ToStringAndClear());

    public void Warning([InterpolatedStringHandlerArgument("")] ref PrivacyInterpolatedStringHandler message) =>
        Log.Write(Category, LogLevel.Warning, message.ToStringAndClear());

    public void Error([InterpolatedStringHandlerArgument("")] ref PrivacyInterpolatedStringHandler message) =>
        Log.Write(Category, LogLevel.Error, message.ToStringAndClear());
}

[InterpolatedStringHandler]
public ref struct PrivacyInterpolatedStringHandler
{
    public const string Redacted = "<private>";

    private StringBuilder? builder;

    public PrivacyInterpolatedStringHandler(int literalLength, int formattedCount, Logger logger)
    {
        _ = formattedCount;
        _ = logger;
        builder = new StringBuilder(literalLength + 16);
    }

    public void AppendLiteral(string value) => builder!.Append(value);

    public void AppendFormatted<T>(T value) => AppendFormatted(value, format: null);

    public void AppendFormatted<T>(T value, string? format)
    {
        var sb = builder!;
        switch (value)
        {
            case PublicValue p:
                sb.Append(p.Text);
                break;
            case bool b:
                sb.Append(b ? "true" : "false");
                break;
            case Enum e:
                sb.Append(e.ToString());
                break;
            case Guid g:
                sb.Append(g.ToString("D"));
                break;
            case TimeSpan t:
                sb.Append(t.TotalMilliseconds.ToString("0", CultureInfo.InvariantCulture)).Append("ms");
                break;
            case IFormattable f when IsNumber(value):
                sb.Append(f.ToString(format, CultureInfo.InvariantCulture));
                break;
            default:
                sb.Append(Redacted);
                break;
        }
    }

    public void AppendFormatted(string? value) => builder!.Append(Redacted);

    public void AppendFormatted(string? value, string? format) => builder!.Append(Redacted);

    public string ToStringAndClear()
    {
        var text = builder?.ToString() ?? string.Empty;
        builder = null;
        return text;
    }

    private static bool IsNumber<T>(T value) => value is sbyte or byte or short or ushort or int or uint or long or ulong
        or float or double or decimal or nint or nuint;
}

/// <summary>Daily log files under <c>&lt;app data&gt;\Logs</c>; keeps the newest <see cref="KeepFiles"/> files.</summary>
public sealed class FileLogSink : ILogSink, IDisposable
{
    public const int KeepFiles = 7;

    private readonly string directory;
    private readonly object gate = new();
    private StreamWriter? writer;
    private DateOnly openDay;
    private bool disposed;

    public FileLogSink(string directory)
    {
        this.directory = directory;
        Directory.CreateDirectory(directory);
        Prune();
    }

    public void Write(DateTimeOffset time, string category, LogLevel level, string message)
    {
        lock (gate)
        {
            if (disposed)
            {
                // A write that raced Dispose (sinks are never removed) must not reopen the file and leak its handle.
                return;
            }

            var day = DateOnly.FromDateTime(time.LocalDateTime);
            if (writer is null || day != openDay)
            {
                writer?.Dispose();
                var path = Path.Combine(directory, $"diduny-{day:yyyyMMdd}.log");
                writer = new StreamWriter(new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.ReadWrite)) { AutoFlush = true };
                openDay = day;
            }

            writer.WriteLine($"{time:yyyy-MM-dd HH:mm:ss.fff} [{level}] {category}: {message}");
        }
    }

    public void Dispose()
    {
        lock (gate)
        {
            disposed = true;
            writer?.Dispose();
            writer = null;
        }
    }

    private void Prune()
    {
        var files = new DirectoryInfo(directory).GetFiles("diduny-*.log")
            .OrderByDescending(f => f.Name, StringComparer.Ordinal)
            .Skip(KeepFiles);
        foreach (var file in files)
        {
            try
            {
                file.Delete();
            }
            catch (IOException)
            {
            }
        }
    }
}
