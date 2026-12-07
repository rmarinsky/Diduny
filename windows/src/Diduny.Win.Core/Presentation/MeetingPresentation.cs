using System.Globalization;
using Diduny.Win.Core.Settings;

namespace Diduny.Win.Core.Presentation;

/// <summary>What the meeting live panel shows (spec 04 section 5.4.2). v1 has Cloud live text or Record only.</summary>
public enum MeetingLiveMode
{
    /// <summary>Diduny Cloud live text with speaker labels (live.meeting.cloud).</summary>
    Cloud,

    /// <summary>No live text; the transcript is made after Stop (live.meeting.record-only).</summary>
    RecordOnly,
}

/// <summary>A short message during or after a meeting (spec 03 section 1.3). The app maps it to a string.</summary>
public enum MeetingNotice
{
    StopCurrentRecordingFirst,
    SystemAudioInterrupted,
    SystemAudioReconnected,
    MicrophoneChanged,
    MicrophoneReconnected,

    /// <summary>"%@ unavailable. Using System Default…": takes the device name (shown, never logged).</summary>
    MicrophoneFallback,
    MicrophoneUnavailable,
    TranscribingInBackground,
    WokeAfterSleep,
}

/// <summary>One speaker turn of the live meeting text. <see cref="Speaker"/> is null without diarization.</summary>
public sealed record MeetingLiveLine(string? Speaker, string Text);

/// <summary>Pure rules of the meeting UI: tile caption, tray title, notice timing, live lines, Audio settings.</summary>
public static class MeetingPresentation
{
    /// <summary>Port of: ModesViewModel.silenceOptions(for: .meeting) (Diduny/Features/Settings/Modes/ModesViewModel.swift): 30, 60, 120 s,
    /// plus a stored value that is not one of them.</summary>
    public static IReadOnlyList<double> SilenceOptions(double stored)
    {
        double[] options = [30, 60, 120];
        return options.Contains(stored) ? options : [.. options.Append(stored).Order()];
    }

    /// <summary>Port of: AudioSettingsText.gainPercent: "100%".</summary>
    public static string GainPercent(double gain) =>
        string.Create(CultureInfo.InvariantCulture, $"{(int)Math.Round(gain * 100, MidpointRounding.AwayFromZero)}%");

    /// <summary>Port of: AudioSettingsText.showsMicrophoneLevel: the mic gain matters only when the mic is recorded.</summary>
    public static bool ShowsMicrophoneLevel(MeetingAudioSource source) => source == MeetingAudioSource.SystemPlusMicrophone;

    /// <summary>The Record meeting tile caption key: "System + mic" or "System audio".</summary>
    public static string TileCaptionKey(MeetingAudioSource source) =>
        source == MeetingAudioSource.SystemOnly ? "Panel_TileMeetingCaptionSystem" : "Panel_TileMeetingCaptionSystemMic";

    /// <summary>Port of: MenuBarContentView.meetingTitle: the tray item key for the meeting state.</summary>
    public static string TrayTitleKey(MeetingTrayState state) => state switch
    {
        MeetingTrayState.Recording => "Tray_StopMeeting",
        MeetingTrayState.Processing => "Tray_ProcessingMeeting",
        _ => "Tray_Meeting",
    };

    /// <summary>How long a notice shows (spec 03 section 1.3).</summary>
    public static TimeSpan Duration(MeetingNotice notice) => notice switch
    {
        MeetingNotice.StopCurrentRecordingFirst => TimeSpan.FromSeconds(1.5),
        MeetingNotice.WokeAfterSleep => TimeSpan.FromSeconds(5),
        _ => TimeSpan.FromSeconds(2),
    };

    /// <summary>"Chapter N added" shows for 1.0 s (spec 03 section 1.4).</summary>
    public static TimeSpan ChapterAddedDuration { get; } = TimeSpan.FromSeconds(1);

    /// <summary>Joins consecutive segments of the same speaker into one turn; empty segments go.</summary>
    public static IReadOnlyList<MeetingLiveLine> Turns(IEnumerable<MeetingLiveLine> segments)
    {
        ArgumentNullException.ThrowIfNull(segments);
        var turns = new List<MeetingLiveLine>();
        foreach (var segment in segments)
        {
            var text = segment.Text.Trim();
            if (text.Length == 0)
            {
                continue;
            }

            var speaker = string.IsNullOrWhiteSpace(segment.Speaker) ? null : segment.Speaker.Trim();
            if (turns.Count > 0 && turns[^1].Speaker == speaker)
            {
                turns[^1] = turns[^1] with { Text = turns[^1].Text + " " + text };
            }
            else
            {
                turns.Add(new MeetingLiveLine(speaker, text));
            }
        }

        return turns;
    }

    /// <summary>A bare speaker number ("1") is shown as "Speaker 1" in the app language; any other label ("Me", "Others",
    /// "Я", "Speaker A") stays as it is, the same rule as <c>TimedTranscriptSegment.SpeakerLabel</c> (spec 11 section 6.3).
    /// Returns the number, or null when the label is not a bare number.</summary>
    public static int? SpeakerNumber(string speaker) =>
        int.TryParse(speaker, NumberStyles.None, CultureInfo.InvariantCulture, out var n) ? n : null;

    /// <summary>The plain text of the turns, "Speaker: text" per line, for Copy.</summary>
    public static string PlainText(IEnumerable<(string? Label, string Text)> turns) =>
        string.Join(Environment.NewLine, turns.Select(t => t.Label is null ? t.Text : t.Label + ": " + t.Text));

    /// <summary>Minutes and seconds of the outcome subtitle ("6 min 22 s"); minutes is 0 under one minute.</summary>
    public static (int Minutes, int Seconds) DurationParts(TimeSpan duration)
    {
        var total = Math.Max(0, (int)Math.Round(duration.TotalSeconds));
        return (total / 60, total % 60);
    }
}

/// <summary>The meeting state the tray item shows (spec 05 section 2.3).</summary>
public enum MeetingTrayState
{
    Idle,
    Recording,
    Processing,
}
