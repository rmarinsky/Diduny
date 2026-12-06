using System.Globalization;
using System.Text.Json;
using Diduny.Win.Core.Library;

namespace Diduny.Win.Core.Meetings;

// Port of: InProgressRecordingManifest (Diduny/Core/Storage/InProgressRecordingManifest.swift)
/// <summary>
/// <c>manifest.json</c> of one in-progress meeting (spec 08 section 5.2, schema 1). Properties are declared in key
/// order, so the file has sorted keys as on the Mac.
/// </summary>
public sealed record InProgressRecordingManifest
{
    public const int CurrentSchemaVersion = 1;

    public enum RecordingTypeKind
    {
        Voice,
        Meeting,
        Translation,
        MeetingTranslation,
    }

    public required AudioConfigInfo AudioConfig { get; init; }

    public required IReadOnlyList<ChunkEntry> Chunks { get; init; }

    public required Guid Id { get; init; }

    public required DateTimeOffset LastWriteAt { get; init; }

    /// <summary>Set when sleep interrupted the session.</summary>
    public required bool RecordingInterruptedBySleep { get; init; }

    public required int SchemaVersion { get; init; }

    /// <summary>Null for meetings.</summary>
    public RecordingDeviceInfo? SourceDevice { get; init; }

    public required DateTimeOffset StartedAt { get; init; }

    public required RecordingTypeKind Type { get; init; }

    public sealed record AudioConfigInfo
    {
        public static readonly AudioConfigInfo MeetingChunks = new() { BitDepth = 16, Channels = 1, SampleRate = MeetingWav.SampleRate };

        public required int BitDepth { get; init; }

        public required int Channels { get; init; }

        public required double SampleRate { get; init; }
    }

    public sealed record ChunkEntry
    {
        /// <summary>Bytes when closed; 0 for the open chunk.</summary>
        public required long ByteCount { get; init; }

        /// <summary>Null for the open chunk, or a chunk that did not close (crash).</summary>
        public DateTimeOffset? ClosedAt { get; init; }

        public required double DurationSeconds { get; init; }

        public required string Filename { get; init; }

        /// <summary>1-based.</summary>
        public required int Index { get; init; }
    }

    /// <summary>The <see cref="RecordingType"/> of the library row.</summary>
    public RecordingType LibraryType => Type switch
    {
        RecordingTypeKind.Voice => RecordingType.Voice,
        RecordingTypeKind.Translation => RecordingType.Translation,
        RecordingTypeKind.MeetingTranslation => RecordingType.MeetingTranslation,
        _ => RecordingType.Meeting,
    };
}

// Port of: InProgressRecordingStore (Diduny/Core/Storage/InProgressRecordingStore.swift)
/// <summary>
/// <c>InProgressRecordings\</c>: one folder per meeting in progress, named by the uppercase UUID (spec 08 section 5.1).
/// Thread-safe: each call works on files only.
/// </summary>
public sealed class InProgressRecordingStore
{
    public const string ManifestFileName = "manifest.json";
    public const string TracksFileName = "tracks.wav";
    public const string StitchedFileName = "stitched.wav";
    public const string StitchedRecoveryFileName = "stitched-recovery.wav";

    private static readonly JsonSerializerOptions ManifestJson = new(LibraryJson.Options) { WriteIndented = true };

    public InProgressRecordingStore(string baseDirectory)
    {
        BaseDirectory = baseDirectory;
        Directory.CreateDirectory(baseDirectory);
    }

    public string BaseDirectory { get; }

    /// <summary>Stable chunk name: 3 digits keep the order up to 999 chunks (83 h).</summary>
    public static string ChunkFileName(int index) => string.Create(CultureInfo.InvariantCulture, $"chunk_{index:000}.wav");

    /// <summary>The folder of <paramref name="recordingId"/>, created when absent.</summary>
    public string DirectoryPath(Guid recordingId)
    {
        var directory = FolderPath(recordingId);
        Directory.CreateDirectory(directory);
        return directory;
    }

    public string ChunkPath(Guid recordingId, int index = 1) => Path.Combine(DirectoryPath(recordingId), ChunkFileName(index));

    /// <summary>Writes <c>manifest.json</c> atomically: <c>manifest.json.tmp</c>, flushed to disk, then replace.</summary>
    public void WriteManifest(InProgressRecordingManifest manifest, Guid recordingId)
    {
        var directory = DirectoryPath(recordingId);
        var path = Path.Combine(directory, ManifestFileName);
        var temp = path + ".tmp";
        using (var stream = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None))
        {
            stream.Write(JsonSerializer.SerializeToUtf8Bytes(manifest, ManifestJson));
            stream.Flush(flushToDisk: true);
        }

        // MoveFileEx(MOVEFILE_REPLACE_EXISTING | MOVEFILE_WRITE_THROUGH) underneath on Windows.
        File.Move(temp, path, overwrite: true);
    }

    /// <summary>Null when no folder or manifest exists. Throws <see cref="JsonException"/> on a damaged manifest.</summary>
    public InProgressRecordingManifest? ReadManifest(Guid recordingId)
    {
        var path = Path.Combine(FolderPath(recordingId), ManifestFileName);
        return File.Exists(path) ? JsonSerializer.Deserialize<InProgressRecordingManifest>(File.ReadAllBytes(path), ManifestJson) : null;
    }

    /// <summary>UUIDs of the folders under <c>InProgressRecordings\</c>; other names (staged deletes) are ignored.</summary>
    public IReadOnlyList<Guid> AllInProgressRecordingIds() =>
        Directory.Exists(BaseDirectory)
            ? [.. Directory.EnumerateDirectories(BaseDirectory)
                .Select(Path.GetFileName)
                .Select(name => Guid.TryParseExact(name, "D", out var id) ? id : (Guid?)null)
                .OfType<Guid>()]
            : [];

    public bool Exists(Guid recordingId) => Directory.Exists(FolderPath(recordingId));

    /// <summary>Removes the folder after the audio is safely in the library (or discarded).</summary>
    public void Cleanup(Guid recordingId)
    {
        var directory = FolderPath(recordingId);
        if (Directory.Exists(directory))
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    private string FolderPath(Guid recordingId) => Path.Combine(BaseDirectory, RecordingsLibraryStorage.UuidString(recordingId));
}
