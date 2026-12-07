using System.Globalization;

namespace Diduny.Win.Core.Presentation;

/// <summary>Recording type as the Recordings list shows it (spec 05 section 3.2, spec 08 section 3.2).</summary>
public enum RecordingRowKind
{
    Voice,
    Translation,
    Meeting,
    MeetingTranslation,
    FileTranscription,
}

/// <summary>Processing status as the Recordings list shows it (spec 05 section 3.3, spec 08 section 3.3).</summary>
public enum RecordingRowStatus
{
    Unprocessed,
    Processing,
    Transcribed,
    Translated,
    Failed,
    PartiallyRecovered,
    Recording,
    NeedsRecovery,
}

/// <summary>The row's main action button next to Delete. Port of: RecordingRowView.PrimaryAction.</summary>
public enum RecordingPrimaryAction
{
    Hidden,
    Transcribe,
    Copy,
}

/// <summary>Which form the date line takes. Port of: RecordingRowView.dayText.</summary>
public enum RecordingDayKind
{
    /// <summary>"Today, HH:mm".</summary>
    Today,

    /// <summary>"Yesterday".</summary>
    Yesterday,

    /// <summary>Short weekday name, under 7 days ago.</summary>
    Weekday,

    /// <summary>Short date.</summary>
    Date,
}

/// <summary>
/// What one row of the Recordings list needs. The library adapter fills it from a <c>Recording</c> (spec 08 section 3.1).
/// </summary>
/// <param name="Title">The user's title, meeting title or file name (<c>specificTitle</c>); null for the type-and-time title.</param>
/// <param name="TranscriptText">The current display transcript (<c>displayTranscriptText</c>); null or empty when none.</param>
/// <param name="StatusDetail">Live hint ("Reconnecting…") while recording; why recovery failed for needsRecovery.</param>
/// <param name="Recovered">recoverySource is set: the orange "Recovered" badge.</param>
/// <param name="HasPlayableAudio">The audio file exists and is final.</param>
/// <param name="Queued">Processing waits in the queue (else it transcribes now).</param>
/// <param name="Progress">Processing progress 0...1 when known.</param>
/// <param name="Segments">Timed transcript segments (meetings); null without them. The detail pane shows them.</param>
/// <param name="Chapters">Meeting chapters (Ctrl+Alt+B); null without them.</param>
/// <param name="TranslationTarget">Target language code of a translation row.</param>
/// <param name="TranscriptSource">Who made the current transcript, for the detail's source line.</param>
/// <param name="ProcessedAt">When the current transcript was made.</param>
/// <param name="Source">P7 C: the library row it came from (search, day view, organize); null in older fakes.</param>
public sealed record RecordingRowItem(
    Guid Id,
    DateTimeOffset CreatedAt,
    DateTimeOffset? EndedAt,
    RecordingRowKind Kind,
    RecordingRowStatus Status,
    double DurationSeconds,
    string? Title = null,
    string? TranscriptText = null,
    string? ErrorMessage = null,
    string? StatusDetail = null,
    bool Recovered = false,
    bool HasPlayableAudio = true,
    bool Queued = false,
    double? Progress = null,
    IReadOnlyList<Library.TimedTranscriptSegment>? Segments = null,
    IReadOnlyList<Library.MeetingChapter>? Chapters = null,
    string? TranslationTarget = null,
    TranscriptSourceKind TranscriptSource = TranscriptSourceKind.Cloud,
    DateTimeOffset? ProcessedAt = null,
    Library.Recording? Source = null);

/// <summary>Port of: RecordingRowView (Diduny/Features/RecordingsLibrary/RecordingRowView.swift), the parts without UI.</summary>
public static class RecordingRowRules
{
    /// <summary>Port of: RecordingRowView.primaryAction(for:). Hidden while processing, recording or needing recovery.</summary>
    public static RecordingPrimaryAction PrimaryAction(RecordingRowItem item) => item.Status switch
    {
        RecordingRowStatus.Processing or RecordingRowStatus.Recording or RecordingRowStatus.NeedsRecovery => RecordingPrimaryAction.Hidden,
        _ => string.IsNullOrEmpty(item.TranscriptText) ? RecordingPrimaryAction.Transcribe : RecordingPrimaryAction.Copy,
    };

    /// <summary>Port of: RecordingRowView.durationText: "m:ss" or "h:mm:ss", whole seconds cut down.</summary>
    public static string DurationText(double seconds)
    {
        var total = double.IsFinite(seconds) && seconds > 0 ? (long)seconds : 0;
        var h = total / 3600;
        var m = total % 3600 / 60;
        var s = total % 60;
        return h > 0
            ? string.Create(CultureInfo.InvariantCulture, $"{h}:{m:00}:{s:00}")
            : string.Create(CultureInfo.InvariantCulture, $"{m}:{s:00}");
    }

    /// <summary>Port of: RecordingRowView.dayText. <paramref name="created"/> and <paramref name="now"/> are local times.</summary>
    public static RecordingDayKind DayKind(DateTime created, DateTime now)
    {
        if (created.Date == now.Date)
        {
            return RecordingDayKind.Today;
        }

        if (created.Date == now.Date.AddDays(-1))
        {
            return RecordingDayKind.Yesterday;
        }

        // Calendar.dateComponents([.day], from:to:) counts whole 24-hour days.
        var daysAgo = (int)Math.Floor((now - created).TotalDays);
        return daysAgo < 7 ? RecordingDayKind.Weekday : RecordingDayKind.Date;
    }

    /// <summary>The "HH:mm–HH:mm" part of the type-and-time title; "HH:mm–…" while recording.</summary>
    public static string TimeRange(RecordingRowItem item, TimeZoneInfo zone)
    {
        var start = TimeZoneInfo.ConvertTime(item.CreatedAt, zone).ToString("HH:mm", CultureInfo.InvariantCulture);
        if (item.Status == RecordingRowStatus.Recording)
        {
            return start + "–…";
        }

        var ended = item.EndedAt ?? (item.DurationSeconds > 0 ? item.CreatedAt.AddSeconds(item.DurationSeconds) : null);
        return ended is DateTimeOffset end
            ? start + "–" + TimeZoneInfo.ConvertTime(end, zone).ToString("HH:mm", CultureInfo.InvariantCulture)
            : start;
    }

    /// <summary>The preview line is red for a failure and for a recovery that failed. Port of: RecordingRowView.previewColor.</summary>
    public static bool PreviewIsError(RecordingRowItem item) =>
        item.Status == RecordingRowStatus.Failed
        || (item.Status == RecordingRowStatus.NeedsRecovery && !string.IsNullOrEmpty(item.StatusDetail));

    /// <summary>Spec 08 section 3.3: delete refuses a row that records now.</summary>
    public static bool CanDelete(RecordingRowItem item) => item.Status != RecordingRowStatus.Recording;
}
