using System.Globalization;
using System.Reflection;
using System.Text.Json;
using Diduny.Win.Core.Library;
using Diduny.Win.Core.Settings;

namespace Diduny.Win.Cli;

/// <summary>A message for the user; printed as <c>diduny: &lt;message&gt;</c> with exit code 1.</summary>
public sealed class CliException(string message) : Exception(message);

/// <summary>Where the tool runs: the build's channel and library, the user's home, whether Diduny runs. Tests pass their own.</summary>
public sealed class CliEnvironment
{
#if DEV_BUILD
    public const AppChannel BuildChannel = AppChannel.Dev;
#else
    public const AppChannel BuildChannel = AppChannel.Release;
#endif

    public required string CommandName { get; init; }

    public required string Version { get; init; }

    public required AppChannel Channel { get; init; }

    /// <summary>The library of the Diduny build this tool ships with (<c>%LOCALAPPDATA%\Diduny</c>, <c>Diduny DEV</c>).</summary>
    public required string AppLibraryDirectory { get; init; }

    /// <summary><c>DIDUNY_LIBRARY</c>.</summary>
    public string? LibraryVariable { get; init; }

    public required string HomeDirectory { get; init; }

    /// <summary>Mac <c>NSRunningApplication</c> by bundle id; Windows: the single-instance mutex exists.</summary>
    public required Func<bool> IsAppRunning { get; init; }

    public TimeSpan SendTimeout { get; init; } = TimeSpan.FromSeconds(15);

    public TimeSpan PollInterval { get; init; } = TimeSpan.FromMilliseconds(100);

    public TimeZoneInfo Zone { get; init; } = TimeZoneInfo.Local;

    public Func<DateTimeOffset> Now { get; init; } = () => DateTimeOffset.UtcNow;

    public static CliEnvironment Default() => new()
    {
        CommandName = Path.GetFileNameWithoutExtension(Environment.ProcessPath) is { Length: > 0 } name ? name : "diduny",
        Version = typeof(CliEnvironment).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion.Split('+')[0] ?? "unknown",
        Channel = BuildChannel,
        AppLibraryDirectory = AppPaths.ForChannel(BuildChannel).Root,
        LibraryVariable = Environment.GetEnvironmentVariable("DIDUNY_LIBRARY"),
        HomeDirectory = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
        IsAppRunning = () => IsMutexHeld(BuildChannel),
    };

    /// <summary>The mutex of <c>Services/SingleInstance.cs</c>: <c>Local\Diduny-&lt;channel&gt;-instance</c>.</summary>
    public static bool IsMutexHeld(AppChannel channel)
    {
        if (!OperatingSystem.IsWindows())
        {
            return false;
        }

        if (Mutex.TryOpenExisting($@"Local\Diduny-{channel.HeaderValue()}-instance", out var mutex))
        {
            mutex.Dispose();
            return true;
        }

        return false;
    }
}

// Port of: Library (DidunyCLI/Library.swift)
/// <summary>Reads the Diduny library. Never writes to it: changes go through the app (<see cref="AppCommands"/>).</summary>
public sealed class CliLibrary
{
    private CliLibrary(string directory, bool isAppLibrary)
    {
        Directory = directory;
        IsAppLibrary = isAppLibrary;
    }

    public string Directory { get; }

    /// <summary>
    /// True for the library of the app this tool ships with, the only one a running Diduny watches for changes.
    /// <c>--library</c> and <c>DIDUNY_LIBRARY</c> folders can be read, not changed.
    /// </summary>
    public bool IsAppLibrary { get; }

    public string MetadataPath => Path.Combine(Directory, "recordings_metadata.json");

    /// <summary>The app's settings.json in this folder (vocabulary and replacements for typing review).</summary>
    public string SettingsPath => Path.Combine(Directory, "settings.json");

    public static CliLibrary Locate(string? option, CliEnvironment environment)
    {
        var appDirectory = environment.AppLibraryDirectory;
        if ((option ?? environment.LibraryVariable) is { Length: > 0 } path)
        {
            var directory = Path.GetFullPath(ExpandHome(path, environment.HomeDirectory));
            return new CliLibrary(directory, SamePath(directory, appDirectory));
        }

        return new CliLibrary(appDirectory, true);
    }

    public IReadOnlyList<Recording> Load()
    {
        if (!File.Exists(MetadataPath))
        {
            throw new CliException($"No Diduny library at {Directory}. Record something in Diduny first, or pass --library <folder>.");
        }

        try
        {
            var recordings = LibraryJson.Deserialize<List<Recording>>(File.ReadAllBytes(MetadataPath)) ?? [];
            return [.. recordings.OrderByDescending(r => r.CreatedAt)];
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException or NotSupportedException)
        {
            throw new CliException($"Could not read {MetadataPath}. It may come from a newer Diduny than this tool.");
        }
    }

    public string AudioPath(Recording recording) => Path.Combine(Directory, "Recordings", recording.AudioFileName);

    /// <summary><c>latest</c>, a full id, or the first characters of one (as <c>meetings list</c> prints).</summary>
    public static Recording Find(string reference, IReadOnlyList<Recording> recordings)
    {
        if (reference == "latest")
        {
            return recordings.Count > 0 ? recordings[0] : throw new CliException("No recordings match.");
        }

        var prefix = reference.ToLowerInvariant();
        var matches = recordings.Where(r => r.Id.ToString("D").StartsWith(prefix, StringComparison.Ordinal)).ToList();
        if (matches.Count == 0)
        {
            throw new CliException($"No recording with id {reference}.");
        }

        return matches.Count == 1 ? matches[0] : throw new CliException($"{reference} matches {matches.Count} recordings; use more characters.");
    }

    private static string ExpandHome(string path, string home) =>
        path == "~" ? home : path.StartsWith("~/", StringComparison.Ordinal) || path.StartsWith(@"~\", StringComparison.Ordinal) ? Path.Combine(home, path[2..]) : path;

    private static bool SamePath(string a, string b) =>
        string.Equals(Path.GetFullPath(a).TrimEnd('\\', '/'), Path.GetFullPath(b).TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase);
}

// Port of: TypeFilter (DidunyCLI/Library.swift)
/// <summary>Which recordings a command covers. Meetings by default.</summary>
public enum TypeFilter
{
    Meetings,
    Voice,
    Translations,
    Files,
    All,
}

public static class TypeFilters
{
    public static readonly IReadOnlyList<string> Names = ["meetings", "voice", "translations", "files", "all"];

    public static TypeFilter? Parse(string text) => Names.ToList().IndexOf(text) is var i and >= 0 ? (TypeFilter)i : null;

    public static bool Includes(this TypeFilter filter, RecordingType type) => filter switch
    {
        TypeFilter.Meetings => type is RecordingType.Meeting or RecordingType.MeetingTranslation,
        TypeFilter.Voice => type == RecordingType.Voice,
        TypeFilter.Translations => type is RecordingType.Translation or RecordingType.MeetingTranslation,
        TypeFilter.Files => type == RecordingType.FileTranscription,
        _ => true,
    };

    // Port of: parseSince (DidunyCLI/Library.swift)
    /// <summary>"7d", "24h", "2w", or a date like 2026-11-01 (local midnight).</summary>
    public static DateTimeOffset ParseSince(string text, DateTimeOffset now, TimeZoneInfo zone)
    {
        var units = new Dictionary<char, double> { ['h'] = 3600, ['d'] = 86400, ['w'] = 604_800 };
        if (text.Length > 1 && units.TryGetValue(text[^1], out var seconds)
            && double.TryParse(text[..^1], NumberStyles.Float, CultureInfo.InvariantCulture, out var count))
        {
            return now.AddSeconds(-count * seconds);
        }

        if (DateTime.TryParseExact(text, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date))
        {
            return new DateTimeOffset(date, zone.GetUtcOffset(date));
        }

        throw new CliException("--since takes 24h, 7d, 2w or a date like 2026-11-01.");
    }
}

// Port of: Arguments (DidunyCLI/main.swift)
public sealed class CliArguments
{
    private static readonly HashSet<string> Valued = ["--since", "--type", "--limit", "--library", "--person", "--project", "--tag", "--model", "--kind"];

    public CliArguments(IReadOnlyList<string> raw)
    {
        var index = 0;
        while (index < raw.Count)
        {
            var item = raw[index];
            if (Valued.Contains(item))
            {
                if (index + 1 >= raw.Count)
                {
                    throw new CliException($"{item} needs a value.");
                }

                Options[item] = raw[index + 1];
                index += 2;
            }
            else if (item.StartsWith("--", StringComparison.Ordinal) && item.IndexOf('=', StringComparison.Ordinal) is var equals and > 0 && Valued.Contains(item[..equals]))
            {
                Options[item[..equals]] = item[(equals + 1)..];
                index += 1;
            }
            else if (item.StartsWith("--", StringComparison.Ordinal) || item == "-h")
            {
                Flags.Add(item);
                index += 1;
            }
            else
            {
                Positional.Add(item);
                index += 1;
            }
        }
    }

    public List<string> Positional { get; } = [];

    public HashSet<string> Flags { get; } = new(StringComparer.Ordinal);

    public Dictionary<string, string> Options { get; } = new(StringComparer.Ordinal);

    public bool Json => Flags.Contains("--json");

    public string? Option(string name) => Options.GetValueOrDefault(name);

    public int Limit(int fallback) => int.TryParse(Option("--limit"), NumberStyles.Integer, CultureInfo.InvariantCulture, out var limit) ? limit : fallback;
}
