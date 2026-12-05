using System.Text.Json;
using System.Text.Json.Nodes;
using Diduny.Win.Core.Library;
using Diduny.Win.Core.Settings;
using Diduny.Win.Core.Time;

namespace Diduny.Win.Core.Tests.Library;

internal sealed class FixedClock(DateTimeOffset now) : IWallClock
{
    public DateTimeOffset UtcNow { get; set; } = now;
}

/// <summary>A temp app folder per test, deleted afterwards.</summary>
public abstract class LibraryTestBase : IDisposable
{
    protected LibraryTestBase()
    {
        Root = Path.Combine(Path.GetTempPath(), "diduny-library-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Root);
        Paths = new AppPaths(Root);
    }

    protected static readonly DateTimeOffset Now = new(2026, 12, 3, 12, 0, 0, TimeSpan.Zero);

    internal FixedClock Clock { get; } = new(Now);

    protected string Root { get; }

    protected AppPaths Paths { get; }

    protected HistoryRetentionPolicy DictationRetention { get; set; } = HistoryRetentionPolicy.Forever;

    protected HistoryRetentionPolicy MeetingRetention { get; set; } = HistoryRetentionPolicy.Forever;

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(Root))
            {
                Directory.Delete(Root, recursive: true);
            }
        }
        catch (IOException)
        {
        }

        GC.SuppressFinalize(this);
    }

    internal RecordingsLibraryStorageOptions Options(
        Action<string>? remover = null,
        Func<RecordingDeletionRecovery, string, bool>? commitWriter = null,
        Func<IReadOnlyList<Recording>, string, bool>? metadataWriter = null,
        Func<IReadOnlyList<UsageStatRow>, string, bool>? archiveWriter = null) => new()
        {
            Clock = Clock,
            RetentionPolicy = t => t.IsMeetingLike() ? MeetingRetention : DictationRetention,
            TimeZone = TimeZoneInfo.Utc,
            DeletionRecoveryRemover = remover,
            DeletionCommitWriter = commitWriter,
            MetadataWriter = metadataWriter,
            UsageStatsArchiveWriter = archiveWriter,
        };

    internal RecordingsLibraryStorage MakeStorage(RecordingsLibraryStorageOptions? options = null) =>
        new(Paths, options ?? Options());

    internal static Guid SaveVoice(RecordingsLibraryStorage storage, string? text = "hi", double duration = 2, DateTimeOffset? createdAt = null) =>
        storage.SaveRecording([1, 2, 3], new NewRecording
        {
            Type = RecordingType.Voice,
            DurationSeconds = duration,
            TranscriptionText = text,
            CreatedAt = createdAt,
        }, forceSave: true) ?? throw new InvalidOperationException("not saved");

    internal static Recording Row(Guid id, ProcessingStatus status, string audioFileName = "", RecordingType type = RecordingType.Meeting) => new()
    {
        Id = id,
        CreatedAt = Now.AddHours(-1),
        Type = type,
        AudioFileName = audioFileName,
        DurationSeconds = 0,
        FileSizeBytes = 0,
        Status = status,
    };

    protected void WriteMetadata(IEnumerable<Recording> rows) =>
        File.WriteAllBytes(Paths.RecordingsMetadataFile, LibraryJson.Serialize(rows.ToList()));

    protected List<Recording> ReadMetadata() =>
        LibraryJson.Deserialize<List<Recording>>(File.ReadAllBytes(Paths.RecordingsMetadataFile))!;

    protected void WriteJournal(string path, RecordingDeletionRecovery journal) =>
        File.WriteAllBytes(path, LibraryJson.Serialize(journal));

    protected string AudioFile(string name, string content = "audio")
    {
        Directory.CreateDirectory(Paths.RecordingsDirectory);
        var path = Path.Combine(Paths.RecordingsDirectory, name);
        File.WriteAllText(path, content);
        return path;
    }

    protected static string Fixture(string name) => Path.Combine(AppContext.BaseDirectory, "fixtures", name);
}

internal static class JsonAssert
{
    /// <summary>Compares two JSON documents: key order ignored, numbers by value.</summary>
    public static void Equivalent(string expected, string actual)
    {
        var e = JsonNode.Parse(expected);
        var a = JsonNode.Parse(actual);
        var path = Diff(e, a, "$");
        Assert.True(path is null, $"JSON differs at {path}\nexpected: {e?.ToJsonString()}\nactual:   {a?.ToJsonString()}");
    }

    private static string? Diff(JsonNode? e, JsonNode? a, string path)
    {
        switch (e)
        {
            case null:
                return a is null ? null : path;
            case JsonObject eo:
                if (a is not JsonObject ao || eo.Count != ao.Count)
                {
                    return path;
                }

                foreach (var (key, value) in eo)
                {
                    if (!ao.TryGetPropertyValue(key, out var other))
                    {
                        return path + "." + key;
                    }

                    if (Diff(value, other, path + "." + key) is { } d)
                    {
                        return d;
                    }
                }

                return null;
            case JsonArray ea:
                if (a is not JsonArray aa || ea.Count != aa.Count)
                {
                    return path;
                }

                for (var i = 0; i < ea.Count; i++)
                {
                    if (Diff(ea[i], aa[i], $"{path}[{i}]") is { } d)
                    {
                        return d;
                    }
                }

                return null;
            default:
                var ev = e.AsValue();
                if (a is not JsonValue av || ev.GetValueKind() != av.GetValueKind())
                {
                    return path;
                }

                return ev.GetValueKind() == JsonValueKind.Number
                    ? ev.GetValue<double>() == av.GetValue<double>() ? null : path
                    : ev.ToJsonString() == av.ToJsonString() ? null : path;
        }
    }
}
