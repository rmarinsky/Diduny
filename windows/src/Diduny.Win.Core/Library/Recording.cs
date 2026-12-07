using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Diduny.Win.Core.Library;

// Port of: RecordingDeviceInfo (Diduny/Core/Models/Recording.swift)
public sealed record RecordingDeviceInfo
{
    public required string Uid { get; init; }

    public required string Name { get; init; }

    public required string TransportType { get; init; }

    public required double SampleRate { get; init; }

    public required int ChannelCount { get; init; }

    public required bool WasDefaultRoute { get; init; }
}

// Port of: RecoverySource (Diduny/Core/Models/Recording.swift)
/// <summary>How a recording entered the library through a non-normal stop path. Null means a normal stop.</summary>
public enum RecoverySource
{
    /// <summary>Put together from an orphaned in-progress session (crash, kill, sleep).</summary>
    OrphanedSession,
}

// Port of: TimedTranscriptSegment (Diduny/Core/Models/Recording.swift)
public sealed record TimedTranscriptSegment
{
    public required int StartMilliseconds { get; init; }

    public int? EndMilliseconds { get; init; }

    public string? Speaker { get; init; }

    public required string Text { get; init; }

    public string TimestampLabel
    {
        get
        {
            var totalSeconds = Math.Max(0, StartMilliseconds) / 1000;
            var hours = totalSeconds / 3600;
            var minutes = totalSeconds % 3600 / 60;
            var seconds = totalSeconds % 60;
            return hours > 0
                ? string.Format(CultureInfo.InvariantCulture, "{0}:{1:00}:{2:00}", hours, minutes, seconds)
                : string.Format(CultureInfo.InvariantCulture, "{0:00}:{1:00}", minutes, seconds);
        }
    }

    /// <summary>
    /// "Speaker 1" for a bare number; any other label ("Speaker 2", "Me", "Others", "Я") stays as stored. Null without
    /// diarization. Windows rule (spec 11 section 6.3): the Mac prefixes "Speaker " to every label that does not start
    /// with "speaker", which would show "Speaker Me" for the local Me / Others labels.
    /// </summary>
    public string? SpeakerLabel
    {
        get
        {
            var trimmed = Speaker?.Trim();
            if (string.IsNullOrEmpty(trimmed))
            {
                return null;
            }

            return int.TryParse(trimmed, NumberStyles.None, CultureInfo.InvariantCulture, out _) ? "Speaker " + trimmed : trimmed;
        }
    }

    public string FormattedLine => SpeakerLabel is { } label
        ? $"[{TimestampLabel}] {label}: {Text}"
        : $"[{TimestampLabel}] {Text}";
}

// Port of: TimedTranscriptRenderer (Diduny/Core/Models/Recording.swift)
public static class TimedTranscriptRenderer
{
    /// <summary><c>[mm:ss] Speaker N: text</c> blocks split by an empty line; the plain text without segments.</summary>
    public static string Render(IReadOnlyList<TimedTranscriptSegment>? segments, string fallbackText)
    {
        if (segments is null || segments.Count == 0)
        {
            return fallbackText;
        }

        var rendered = string.Join("\n\n", segments.Select(s => s.FormattedLine));
        return rendered.Length == 0 ? fallbackText : rendered;
    }
}

// Port of: AudioTrimRange (Diduny/Core/Models/AudioTrimRange.swift)
/// <summary>Selected interval in the original audio's time coordinates.</summary>
public sealed record AudioTrimRange
{
    public required double StartSeconds { get; init; }

    public required double EndSeconds { get; init; }

    public double DurationSeconds => EndSeconds - StartSeconds;

    public bool IsValid(double duration) =>
        double.IsFinite(duration) && duration > 0
        && double.IsFinite(StartSeconds) && double.IsFinite(EndSeconds)
        && StartSeconds >= 0 && StartSeconds < EndSeconds && EndSeconds <= duration;
}

// Port of: MeetingChapter (Diduny/Core/Models/MeetingChapter.swift)
public sealed record MeetingChapter
{
    public required Guid Id { get; init; }

    public required double TimestampSeconds { get; init; }

    public required string Label { get; init; }

    public required DateTimeOffset CreatedAt { get; init; }
}

// Port of: GeneratedTranscriptProvenance (Diduny/Core/Models/RemoteMediaModels.swift)
public sealed record GeneratedTranscriptProvenance
{
    public required string Provider { get; init; }
}

// Port of: RemoteMediaSourceMetadata (Diduny/Core/Models/RemoteMediaModels.swift). P9; kept so a round-trip keeps it.
public sealed record RemoteMediaSourceMetadata
{
    /// <summary>Port of: YouTubeRemoteMediaSource.provider (Diduny/Core/Services/RemoteMediaService.swift).</summary>
    public const string YouTubeProvider = "youtube";

    public required string Provider { get; init; }

    [JsonPropertyName("mediaID")]
    public required string MediaId { get; init; }

    [JsonPropertyName("canonicalURL")]
    public required string CanonicalUrl { get; init; }

    public required string Title { get; init; }

    public string? ChannelName { get; init; }

    public string? Description { get; init; }
}

// Port of: TranscriptArtifact (Diduny/Core/Models/RemoteMediaModels.swift). P9; kept so a round-trip keeps it.
public sealed record TranscriptArtifact
{
    public enum ArtifactProvenance
    {
        YoutubeAuthored,
        YoutubeAutomatic,
    }

    public required string Text { get; init; }

    public required string LanguageCode { get; init; }

    public required ArtifactProvenance Provenance { get; init; }
}

// Port of: TranscriptVersion (Diduny/Core/Models/Recording.swift)
public sealed record TranscriptVersion
{
    public enum VersionKind
    {
        Cloud,
        Local,
        Translation,
    }

    public required Guid Id { get; init; }

    public required DateTimeOffset CreatedAt { get; init; }

    public required VersionKind Kind { get; init; }

    public string? Provider { get; init; }

    public string? ModelIdentifier { get; init; }

    public string? SourceLanguageCode { get; init; }

    public string? TargetLanguageCode { get; init; }

    public required string Text { get; init; }

    public IReadOnlyList<TimedTranscriptSegment>? Segments { get; init; }

    public GeneratedTranscriptProvenance? Provenance { get; init; }

    public AudioTrimRange? SourceTrimRange { get; init; }

    /// <summary>The transcript as the UI shows it: timestamps and speakers with segments, else the plain text.</summary>
    public string DisplayText => TimedTranscriptRenderer.Render(Segments, Text);
}

// Port of: Recording.RecordingType (Diduny/Core/Models/Recording.swift)
public enum RecordingType
{
    Voice,
    Translation,
    Meeting,
    MeetingTranslation,
    FileTranscription,
}

// Port of: Recording.ProcessingStatus (Diduny/Core/Models/Recording.swift)
public enum ProcessingStatus
{
    Unprocessed,
    Processing,
    Transcribed,
    Translated,
    Failed,

    /// <summary>Recovered audio with some unreadable chunks; the duration covers only the good chunks.</summary>
    PartiallyRecovered,

    /// <summary>Capture is writing now; the row may have no audio file yet.</summary>
    Recording,

    /// <summary>Capture interrupted; the user picks Process, Save or Discard.</summary>
    NeedsRecovery,
}

public static class RecordingTypeExtensions
{
    /// <summary>This type's name as releases up to v2.17.0 saved it into titles (English or Ukrainian).</summary>
    public static IReadOnlySet<string> StoredNamePlaceholders(this RecordingType type) => type switch
    {
        RecordingType.Voice => new HashSet<string>(StringComparer.Ordinal) { "Voice", "Голос" },
        RecordingType.Translation => new HashSet<string>(StringComparer.Ordinal) { "Translation", "Переклад" },
        RecordingType.Meeting => new HashSet<string>(StringComparer.Ordinal) { "Meeting", "Зустріч" },
        RecordingType.MeetingTranslation => new HashSet<string>(StringComparer.Ordinal) { "Meeting Translation", "Переклад зустрічі" },
        _ => new HashSet<string>(StringComparer.Ordinal) { "File Transcription", "Транскрипція файлу" },
    };

    public static bool IsMeetingLike(this RecordingType type) =>
        type is RecordingType.Meeting or RecordingType.MeetingTranslation;

    public static bool UsesTranslatedStatusWhenSavedWithText(this RecordingType type) =>
        type is RecordingType.Translation or RecordingType.MeetingTranslation;

    /// <summary>The Swift raw value, as stored in JSON.</summary>
    public static string RawValue(this RecordingType type) => JsonNamingPolicy.CamelCase.ConvertName(type.ToString());
}

public static class ProcessingStatusExtensions
{
    /// <summary><c>recording</c> and <c>needsRecovery</c>: retention never removes them.</summary>
    public static bool IsInProgressCapture(this ProcessingStatus status) =>
        status is ProcessingStatus.Recording or ProcessingStatus.NeedsRecovery;

    /// <summary>The Swift raw value, as stored in JSON.</summary>
    public static string RawValue(this ProcessingStatus status) => JsonNamingPolicy.CamelCase.ConvertName(status.ToString());
}

// Port of: Recording (Diduny/Core/Models/Recording.swift)
/// <summary>
/// One row of <c>recordings_metadata.json</c> (spec 08 section 3.1). P7 calendar fields are kept as raw JSON so a
/// round-trip keeps them; P9 fields are typed because Overview stats need <see cref="RemoteSource"/>.
/// </summary>
public sealed record Recording
{
    public required Guid Id { get; init; }

    public required DateTimeOffset CreatedAt { get; init; }

    /// <summary>End of the capture. Null while <c>recording</c>, and on old rows.</summary>
    public DateTimeOffset? EndedAt { get; init; }

    public required RecordingType Type { get; init; }

    /// <summary>File name in <c>Recordings\</c>. Empty while the capture has no saved audio yet.</summary>
    public required string AudioFileName { get; init; }

    public required double DurationSeconds { get; init; }

    public required long FileSizeBytes { get; init; }

    public required ProcessingStatus Status { get; init; }

    public string? TranscriptionText { get; init; }

    public string? ErrorMessage { get; init; }

    /// <summary>Short UI hint for live rows; for <c>needsRecovery</c> why recovery failed.</summary>
    public string? StatusDetail { get; init; }

    public DateTimeOffset? ProcessedAt { get; init; }

    public IReadOnlyList<MeetingChapter>? Chapters { get; init; }

    public RecordingDeviceInfo? SourceDevice { get; init; }

    public string? TranslationTargetLanguageCode { get; init; }

    /// <summary>Set when the row came from a recovered session. Never cleared.</summary>
    public RecoverySource? RecoverySource { get; init; }

    public string? SourceFileName { get; init; }

    public long? SourceFileSizeBytes { get; init; }

    public RemoteMediaSourceMetadata? RemoteSource { get; init; }

    public IReadOnlyList<TranscriptArtifact>? SourceCaptionArtifacts { get; init; }

    public GeneratedTranscriptProvenance? GeneratedTranscriptProvenance { get; init; }

    public IReadOnlyList<TimedTranscriptSegment>? TranscriptSegments { get; init; }

    public string? Title { get; init; }

    public string? Description { get; init; }

    public IReadOnlyList<TranscriptVersion>? TranscriptHistory { get; init; }

    /// <summary>Non-destructive selection; duration and audio file always describe the original.</summary>
    public AudioTrimRange? TrimRange { get; init; }

    /// <summary>The calendar event this recording belongs to (spec 12 section 3.2). P7 A.</summary>
    public Calendar.CalendarMeeting? CalendarMeeting { get; init; }

    /// <summary>Two or more overlapping events; the person picks one. P7 A.</summary>
    public IReadOnlyList<Calendar.CalendarMeeting>? CalendarCandidates { get; init; }

    public bool? CalendarLinkDeclined { get; init; }

    public string? Project { get; init; }

    public IReadOnlyList<string>? Tags { get; init; }

    public IReadOnlyList<string>? People { get; init; }

    /// <summary>Speaker label ("Speaker 1") to a person's name. Set only by the user.</summary>
    public IReadOnlyDictionary<string, string>? SpeakerNames { get; init; }

    public double EffectiveDurationSeconds =>
        TrimRange is { } trim && trim.IsValid(DurationSeconds) ? trim.DurationSeconds : DurationSeconds;

    public bool IsYouTubeVideo => RemoteSource?.Provider == RemoteMediaSourceMetadata.YouTubeProvider;

    /// <summary>The title the person typed; an old stored type name ("Meeting", "Зустріч") is not one.</summary>
    public string? CustomTitle
    {
        get
        {
            if (string.IsNullOrWhiteSpace(Title) || Type.StoredNamePlaceholders().Contains(Title))
            {
                return null;
            }

            return Title;
        }
    }

    /// <summary>
    /// Port of: Recording.specificTitle. The typed title, else the linked meeting's title, the video title or the
    /// imported file name. P7 A.
    /// </summary>
    public string? SpecificTitle =>
        CustomTitle
        ?? (string.IsNullOrWhiteSpace(CalendarMeeting?.Title) ? null : CalendarMeeting.Title)
        ?? RemoteSource?.Title
        ?? SourceFileName;

    /// <summary>Why the last recovery attempt failed, for the row and the detail.</summary>
    public string? RecoveryFailureMessage => Status == ProcessingStatus.NeedsRecovery ? StatusDetail : null;

    /// <summary>True when a durable audio file name has been attached.</summary>
    public bool HasAttachedAudio => AudioFileName.Length > 0;

    /// <summary>End time for the UI: <see cref="EndedAt"/>, else <c>createdAt + duration</c> for old rows.</summary>
    public DateTimeOffset? ResolvedEndedAt
    {
        get
        {
            if (EndedAt is { } ended)
            {
                return ended;
            }

            return DurationSeconds > 0 ? CreatedAt.AddSeconds(DurationSeconds) : null;
        }
    }

    /// <summary>All transcript versions; an old row's scalar transcript becomes the one version.</summary>
    [JsonIgnore]
    public IReadOnlyList<TranscriptVersion> ResolvedTranscriptHistory
    {
        get
        {
            if (TranscriptHistory is { Count: > 0 } history)
            {
                return history;
            }

            if (string.IsNullOrEmpty(TranscriptionText))
            {
                return [];
            }

            var provider = GeneratedTranscriptProvenance?.Provider;
            var kind = Status == ProcessingStatus.Translated || TranslationTargetLanguageCode is not null
                ? TranscriptVersion.VersionKind.Translation
                : provider is not null && (provider.Contains("local", StringComparison.OrdinalIgnoreCase)
                    || provider.Contains("whisper", StringComparison.OrdinalIgnoreCase))
                    ? TranscriptVersion.VersionKind.Local
                    : TranscriptVersion.VersionKind.Cloud;
            return
            [
                new TranscriptVersion
                {
                    Id = Id,
                    CreatedAt = ProcessedAt ?? CreatedAt,
                    Kind = kind,
                    Provider = provider,
                    TargetLanguageCode = TranslationTargetLanguageCode,
                    Text = TranscriptionText,
                    Segments = TranscriptSegments,
                    Provenance = GeneratedTranscriptProvenance,
                },
            ];
        }
    }

    public string? DisplayTranscriptText => string.IsNullOrEmpty(TranscriptionText)
        ? null
        : TimedTranscriptRenderer.Render(TranscriptSegments, TranscriptionText);
}

// Port of: UsageStatRow (Diduny/Core/Models/Recording.swift)
/// <summary>The numbers Overview needs from one recording, kept after the recording is deleted.</summary>
public sealed record UsageStatRow
{
    public required Guid Id { get; init; }

    public required DateTimeOffset CreatedAt { get; init; }

    public required RecordingType Type { get; init; }

    public required double DurationSeconds { get; init; }

    public required int WordCount { get; init; }

    public required bool IsYouTube { get; init; }

    public required bool HasReadableTranscript { get; init; }

    public static UsageStatRow From(Recording recording) => From(
        recording.Id, recording.CreatedAt, recording.Type, recording.DurationSeconds,
        recording.TranscriptionText, recording.IsYouTubeVideo);

    public static UsageStatRow From(
        Guid id, DateTimeOffset createdAt, RecordingType type, double durationSeconds, string? transcriptionText, bool isYouTube) => new()
        {
            Id = id,
            CreatedAt = createdAt,
            Type = type,
            DurationSeconds = durationSeconds,
            WordCount = transcriptionText?.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Length ?? 0,
            IsYouTube = isYouTube,
            HasReadableTranscript = !string.IsNullOrWhiteSpace(transcriptionText),
        };
}

// Port of: RecordingStatistics (Diduny/Core/Models/Recording.swift)
public sealed class RecordingStatistics
{
    private readonly int typingWordCount;
    private readonly double typingDurationSeconds;

    public RecordingStatistics(IEnumerable<UsageStatRow> rows)
    {
        var list = rows.ToList();
        RecordingCount = list.Count;
        TotalDurationSeconds = list.Sum(r => r.DurationSeconds);
        VoiceDurationSeconds = list.Where(r => r.Type == RecordingType.Voice).Sum(r => r.DurationSeconds);
        TranslationDurationSeconds = list.Where(r => r.Type == RecordingType.Translation).Sum(r => r.DurationSeconds);
        MeetingDurationSeconds = list.Where(r => r.Type.IsMeetingLike()).Sum(r => r.DurationSeconds);
        ImportedFileDurationSeconds = list.Where(r => r.Type == RecordingType.FileTranscription && !r.IsYouTube).Sum(r => r.DurationSeconds);
        YoutubeDurationSeconds = list.Where(r => r.Type == RecordingType.FileTranscription && r.IsYouTube).Sum(r => r.DurationSeconds);
        TranscribedWordCount = list.Sum(r => r.WordCount);
        var typingRows = list.Where(r => r.Type != RecordingType.FileTranscription).ToList();
        typingWordCount = typingRows.Sum(r => r.WordCount);
        typingDurationSeconds = typingRows.Sum(r => r.DurationSeconds);
        MediaTimeSavedSeconds = list.Where(r => r.Type == RecordingType.FileTranscription && r.HasReadableTranscript).Sum(r => r.DurationSeconds);
    }

    public int RecordingCount { get; }

    public double TotalDurationSeconds { get; }

    public double VoiceDurationSeconds { get; }

    public double TranslationDurationSeconds { get; }

    public double MeetingDurationSeconds { get; }

    public double ImportedFileDurationSeconds { get; }

    public double YoutubeDurationSeconds { get; }

    public int TranscribedWordCount { get; }

    public double MediaTimeSavedSeconds { get; }

    public double TypingTimeSavedSeconds(double wordsPerMinute)
    {
        var typingTime = typingWordCount / Math.Max(wordsPerMinute, 1) * 60;
        return Math.Max(typingTime - typingDurationSeconds, 0);
    }

    public double TotalTimeSavedSeconds(double wordsPerMinute) => TypingTimeSavedSeconds(wordsPerMinute) + MediaTimeSavedSeconds;
}
