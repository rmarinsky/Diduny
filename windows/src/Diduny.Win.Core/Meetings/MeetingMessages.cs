using Diduny.Win.Core.Dictation;

namespace Diduny.Win.Core.Meetings;

/// <summary>
/// Resource keys of the meeting messages (spec 03 section 1.3). EN and UK texts live in the app's .resw files; the
/// controller sends <see cref="DictationMessage"/> values (key, arguments, duration). The shared ones
/// (<see cref="DictationMessageKeys.StopCurrentRecordingFirst"/>, cancel, Esc progress) reuse the dictation keys.
/// </summary>
public static class MeetingMessageKeys
{
    /// <summary>"Chapter {0} added", 1.0 s. {0} = number.</summary>
    public const string ChapterAdded = "Meeting_ChapterAdded";

    /// <summary>"System audio interrupted. Reconnecting…", 2.0 s.</summary>
    public const string SystemAudioLost = "Meeting_SystemAudioLost";

    /// <summary>"System audio reconnected", 2.0 s.</summary>
    public const string SystemAudioRecovered = "Meeting_SystemAudioRecovered";

    /// <summary>"Microphone changed. Reconnecting…", 2.0 s.</summary>
    public const string MicrophoneLost = "Meeting_MicrophoneLost";

    /// <summary>"Microphone reconnected", 2.0 s.</summary>
    public const string MicrophoneRecovered = "Meeting_MicrophoneRecovered";

    /// <summary>"Microphone unavailable. Continuing with system audio", 2.0 s.</summary>
    public const string MicrophoneUnavailable = "Meeting_MicrophoneUnavailable";

    /// <summary>"Transcribing in background", 2.0 s.</summary>
    public const string TranscribingInBackground = "Meeting_TranscribingInBackground";

    /// <summary>Notice: "The whole recording is saved. No engine on this PC can make the transcript yet. …"</summary>
    public const string NothingCanTranscribe = "Meeting_NothingCanTranscribe";

    /// <summary>Error state: "Transcription failed: {0}. Audio saved to Recordings." {0} = the localized reason
    /// (a <see cref="DictationMessage"/> in the arguments).</summary>
    public const string TranscriptionFailedAudioSaved = "Meeting_TranscriptionFailedAudioSaved";

    /// <summary>"Recording stopped. Open Recordings to recover audio.", 5.0 s.</summary>
    public const string StoppedBySleep = "Meeting_StoppedBySleep";

    /// <summary>Row detail and error: "Could not recover meeting audio".</summary>
    public const string RecoveryFailed = "Meeting_RecoveryFailed";

    /// <summary>Error state: "Failed to create recording file".</summary>
    public const string FileCreationFailed = "Meeting_FileCreationFailed";

    /// <summary>Error state: "Failed to start recording".</summary>
    public const string StartFailed = "Meeting_StartFailed";

    /// <summary>Error state, capture broke mid-meeting: "Recording stopped. Open Recordings to recover audio." uses
    /// <see cref="StoppedBySleep"/>'s text on the Mac too; Windows gives it its own key.</summary>
    public const string CaptureFailed = "Meeting_CaptureFailed";

    /// <summary>Row detail: "Reconnecting…".</summary>
    public const string LiveReconnecting = "Meeting_DetailReconnecting";

    /// <summary>Row detail: "Live transcript interrupted — audio still recording".</summary>
    public const string LiveInterrupted = "Meeting_DetailLiveLost";

    /// <summary>Silence countdown: "Stopping in {0}s". {0} = seconds.</summary>
    public const string StoppingIn = "Meeting_StoppingIn";
}

public static class MeetingMessages
{
    public static readonly TimeSpan ChapterDuration = TimeSpan.FromSeconds(1.0);
    public static readonly TimeSpan StatusDuration = TimeSpan.FromSeconds(2.0);
    public static readonly TimeSpan SleepDuration = TimeSpan.FromSeconds(5.0);

    public static DictationMessage ChapterAdded(int number) => new(MeetingMessageKeys.ChapterAdded, ChapterDuration, [number]);

    public static DictationMessage Status(string key) => new(key, StatusDuration);

    public static DictationMessage StoppedBySleep { get; } = new(MeetingMessageKeys.StoppedBySleep, SleepDuration);

    public static DictationMessage TranscribingInBackground { get; } = new(MeetingMessageKeys.TranscribingInBackground, StatusDuration);

    public static DictationMessage NothingCanTranscribe { get; } = new(MeetingMessageKeys.NothingCanTranscribe);

    public static DictationMessage TranscriptionFailed(Exception error) =>
        new(MeetingMessageKeys.TranscriptionFailedAudioSaved, null, [DictationMessages.ForError(error)]);

    /// <summary>The row's <c>statusDetail</c> for a live connection status (Swift
    /// <c>applyMeetingRealtimeConnectionStatus</c>); null clears it. The app stores this key on the row and localizes
    /// it when it shows the row.</summary>
    public static string? LiveStatusDetail(Realtime.RealtimeConnectionStatus status) => status switch
    {
        Realtime.RealtimeConnectionStatus.ConnectingStatus or Realtime.RealtimeConnectionStatus.ReconnectingStatus => MeetingMessageKeys.LiveReconnecting,
        Realtime.RealtimeConnectionStatus.FailedStatus => MeetingMessageKeys.LiveInterrupted,
        _ => null,
    };
}
