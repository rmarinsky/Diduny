using Diduny.Win.Core.Library;

namespace Diduny.Win.Core.Presentation;

/// <summary>A library <see cref="Recording"/> as one row of the Recordings list (spec 05 section 3, spec 08 section 3.1).</summary>
public static class RecordingRowMapper
{
    /// <summary>Prefix of the resource keys that the dictation stores in <c>errorMessage</c> (DictationRecovery).
    /// The app localizes such a value; any other value is shown as stored.</summary>
    public const string MessageKeyPrefix = "Dictation_";

    /// <summary>Meeting row details and errors (spec 03 section 1.3) are stored as keys too.</summary>
    public const string MeetingMessageKeyPrefix = "Meeting_";

    /// <summary>P9 jobs: the cloud job errors of the meeting queue (spec 14 section 12).</summary>
    public const string JobsMessageKeyPrefix = "Jobs_";

    /// <param name="hasPlayableAudio">The audio file exists (<c>RecordingsLibraryStorage.HasPlayableAudio</c>).</param>
    public static RecordingRowItem ToRow(Recording recording, bool hasPlayableAudio)
    {
        // Port of: RecordingVersions.current. The newest version names the source line of the detail pane.
        var current = recording.ResolvedTranscriptHistory.MaxBy(v => v.CreatedAt);
        return new(
            recording.Id,
            recording.CreatedAt,
            recording.ResolvedEndedAt,
            Kind(recording.Type),
            Status(recording.Status),
            recording.EffectiveDurationSeconds,
            Title: recording.CustomTitle ?? (string.IsNullOrWhiteSpace(recording.CalendarMeeting?.Title) ? null : recording.CalendarMeeting.Title), // P7 A
            TranscriptText: recording.DisplayTranscriptText,
            ErrorMessage: recording.ErrorMessage,
            StatusDetail: recording.Status is ProcessingStatus.NeedsRecovery or ProcessingStatus.Recording ? recording.StatusDetail : null,
            Recovered: recording.RecoverySource is not null,
            HasPlayableAudio: hasPlayableAudio && recording.Status != ProcessingStatus.Recording,
            Segments: recording.TranscriptSegments,
            Chapters: recording.Chapters,
            TranslationTarget: recording.TranslationTargetLanguageCode,
            TranscriptSource: current?.Kind switch
            {
                TranscriptVersion.VersionKind.Local => TranscriptSourceKind.Local,
                TranscriptVersion.VersionKind.Translation => TranscriptSourceKind.Translation,
                _ => TranscriptSourceKind.Cloud,
            },
            ProcessedAt: current?.CreatedAt ?? recording.ProcessedAt,
            Source: recording);
    }

    /// <summary>Rows newest first.</summary>
    public static IReadOnlyList<RecordingRowItem> ToRows(IEnumerable<Recording> recordings, Func<Recording, bool> hasPlayableAudio) =>
        [.. recordings.OrderByDescending(r => r.CreatedAt).Select(r => ToRow(r, hasPlayableAudio(r)))];

    public static bool IsMessageKey(string? value) => value is not null
        && (value.StartsWith(MessageKeyPrefix, StringComparison.Ordinal) || value.StartsWith(MeetingMessageKeyPrefix, StringComparison.Ordinal)
            || value.StartsWith(JobsMessageKeyPrefix, StringComparison.Ordinal));

    public static RecordingRowKind Kind(RecordingType type) => type switch
    {
        RecordingType.Voice => RecordingRowKind.Voice,
        RecordingType.Translation => RecordingRowKind.Translation,
        RecordingType.Meeting => RecordingRowKind.Meeting,
        RecordingType.MeetingTranslation => RecordingRowKind.MeetingTranslation,
        _ => RecordingRowKind.FileTranscription,
    };

    public static RecordingRowStatus Status(ProcessingStatus status) => status switch
    {
        ProcessingStatus.Unprocessed => RecordingRowStatus.Unprocessed,
        ProcessingStatus.Processing => RecordingRowStatus.Processing,
        ProcessingStatus.Transcribed => RecordingRowStatus.Transcribed,
        ProcessingStatus.Translated => RecordingRowStatus.Translated,
        ProcessingStatus.Failed => RecordingRowStatus.Failed,
        ProcessingStatus.PartiallyRecovered => RecordingRowStatus.PartiallyRecovered,
        ProcessingStatus.Recording => RecordingRowStatus.Recording,
        _ => RecordingRowStatus.NeedsRecovery,
    };
}
