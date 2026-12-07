using System.Globalization;
using Diduny.Win.Core.Library;

namespace Diduny.Win.Core.Presentation;

/// <summary>Who made the transcript that the detail shows. Port of: TranscriptVersion.Kind.</summary>
public enum TranscriptSourceKind
{
    /// <summary>"Cloud transcript".</summary>
    Cloud,

    /// <summary>"On this PC" (Mac: "On this Mac").</summary>
    Local,

    /// <summary>The language name of the translation.</summary>
    Translation,
}

/// <summary>The one block under the player. Port of: RecordingDetailView.result (spec 05 section 3.8).</summary>
public enum RecordingDetailBody
{
    /// <summary>"Recording in progress — …".</summary>
    InProgress,

    /// <summary>"This recording was interrupted": Recover audio, Recover and transcribe now, Discard.</summary>
    Recovery,

    /// <summary>"Queued" or "Transcribing...", progress, "You can leave this screen."</summary>
    Processing,

    /// <summary>Error text with a warning glyph, then "Try again".</summary>
    Failed,

    /// <summary>"Make a transcript".</summary>
    NoTranscript,

    /// <summary>The transcript with Copy and Transcribe again.</summary>
    Transcript,
}

/// <summary>One transcript segment as the detail draws it: "[mm:ss] Speaker N: text".</summary>
/// <param name="SpeakerNumber">"1" for "Speaker 1" (the app localizes "Speaker {0}"); null when <paramref name="SpeakerName"/> is set or no speaker.</param>
/// <param name="SpeakerName">A provider label that is not "Speaker N", shown as it is.</param>
public sealed record TranscriptLine(double StartSeconds, string Timestamp, string? SpeakerNumber, string? SpeakerName, string Text);

/// <summary>One meeting chapter in the detail. A click seeks the player to <paramref name="Seconds"/>.</summary>
/// <param name="Number">N of the stored "Chapter N" label (the app localizes it); null for any other label.</param>
public sealed record ChapterLine(double Seconds, string Timestamp, int? Number, string Label);

/// <summary>Port of: RecordingDetailView and RecordingResultView (Diduny/Features/RecordingsLibrary), the parts without UI.</summary>
public static class RecordingDetailRules
{
    // Port of: RecordingDetailView.init `_description = State(initialValue: recording.description ?? recording.remoteSource?.description ?? "")`
    /// <summary>The description field's text: the row's own description, else the YouTube description (P9, spec 14 section 9).</summary>
    public static string DescriptionFieldText(Recording recording)
    {
        ArgumentNullException.ThrowIfNull(recording);
        return recording.Description ?? recording.RemoteSource?.Description ?? string.Empty;
    }

    /// <summary>Port of: RecordingDetailView.result: which block shows under the player.</summary>
    public static RecordingDetailBody Body(RecordingRowItem item) => item.Status switch
    {
        RecordingRowStatus.NeedsRecovery => RecordingDetailBody.Recovery,
        RecordingRowStatus.Recording => RecordingDetailBody.InProgress,
        RecordingRowStatus.Processing => RecordingDetailBody.Processing,
        RecordingRowStatus.Failed => RecordingDetailBody.Failed,
        _ => string.IsNullOrEmpty(item.TranscriptText) ? RecordingDetailBody.NoTranscript : RecordingDetailBody.Transcript,
    };

    /// <summary>The player works only with final, playable audio.</summary>
    public static bool CanPlay(RecordingRowItem item) =>
        item.HasPlayableAudio && item.Status is not (RecordingRowStatus.Recording or RecordingRowStatus.NeedsRecovery);

    /// <summary>The segments in time order; empty without segments (then the plain text shows).</summary>
    public static IReadOnlyList<TranscriptLine> Lines(IReadOnlyList<TimedTranscriptSegment>? segments)
    {
        if (segments is null)
        {
            return [];
        }

        return [.. segments
            .Where(s => !string.IsNullOrWhiteSpace(s.Text))
            .OrderBy(s => s.StartMilliseconds)
            .Select(s =>
            {
                var number = SpeakerNumber(s.SpeakerLabel);
                return new TranscriptLine(Math.Max(0, s.StartMilliseconds) / 1000.0, s.TimestampLabel, number,
                    number is null ? s.SpeakerLabel : null, s.Text);
            })];
    }

    /// <summary>"Speaker 1" → "1"; a provider name ("Speaker A", "Roman") → null.</summary>
    public static string? SpeakerNumber(string? speakerLabel)
    {
        const string prefix = "Speaker ";
        if (speakerLabel is null || !speakerLabel.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        var rest = speakerLabel[prefix.Length..].Trim();
        return rest.Length > 0 && rest.All(char.IsAsciiDigit) ? rest : null;
    }

    /// <summary>Chapters in time order, timestamps as the segments write them ("mm:ss", "h:mm:ss").</summary>
    public static IReadOnlyList<ChapterLine> Chapters(IReadOnlyList<MeetingChapter>? chapters)
    {
        if (chapters is null)
        {
            return [];
        }

        return [.. chapters
            .OrderBy(c => c.TimestampSeconds)
            .Select(c =>
            {
                var seconds = double.IsFinite(c.TimestampSeconds) ? Math.Max(0, c.TimestampSeconds) : 0;
                var label = new TimedTranscriptSegment { StartMilliseconds = (int)(seconds * 1000), Text = string.Empty }.TimestampLabel;
                return new ChapterLine(seconds, label, ChapterNumber(c.Label), c.Label);
            })];
    }

    /// <summary>The meeting stores "Chapter N" (MeetingController); N, or null for a label the person typed.</summary>
    public static int? ChapterNumber(string label)
    {
        const string prefix = "Chapter ";
        return label.StartsWith(prefix, StringComparison.Ordinal)
            && int.TryParse(label.AsSpan(prefix.Length), NumberStyles.None, CultureInfo.InvariantCulture, out var n)
            ? n
            : null;
    }

    /// <summary>Port of: RecordingDetailView.formattedDuration: "m:ss", minutes not wrapped into hours.</summary>
    public static string DurationText(RecordingRowItem item)
    {
        var total = item.DurationSeconds > 0
            ? (long)item.DurationSeconds
            : item.EndedAt is DateTimeOffset end ? Math.Max(0, (long)(end - item.CreatedAt).TotalSeconds) : 0;
        return string.Create(CultureInfo.InvariantCulture, $"{total / 60}:{total % 60:00}");
    }

    /// <summary>Port of: AudioPlaybackControlView.formatTime: "m:ss / m:ss".</summary>
    public static string PositionText(double current, double duration) =>
        Clock(current) + " / " + Clock(duration);

    /// <summary>Port of: AudioPlaybackControlView.effectiveDuration: the player's duration once loaded, else the hint.</summary>
    public static double EffectiveDuration(double playerDuration, double hint) =>
        playerDuration > 0 ? playerDuration : Math.Max(hint, 0.01);

    /// <summary>Port of: RecordingsPageLayout.inspectorWidth (sidebar 238, day column cap 1200 + 2 x 24).</summary>
    public static double InspectorWidth(double windowWidth)
    {
        var minimum = windowWidth >= 1700 ? 560 : windowWidth >= 1280 ? 480 : 400;
        var remainder = windowWidth - 238 - (1200 + 24 * 2) - 1;
        return Math.Max(minimum, remainder);
    }

    private static string Clock(double seconds)
    {
        var total = double.IsFinite(seconds) && seconds > 0 ? (long)seconds : 0;
        return string.Create(CultureInfo.InvariantCulture, $"{total / 60}:{total % 60:00}");
    }
}
