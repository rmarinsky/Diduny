using Diduny.Win.Core.Dictation;
using Diduny.Win.Core.Library;
using Diduny.Win.Core.Realtime;
using Diduny.Win.Core.Settings;

namespace Diduny.Win.Core.Meetings;

// The platform pieces of meeting recording (spec 03). Audio sources and power events are in MeetingAudioPorts.cs.
// The app writes adapters for these; tests use fakes.

/// <summary>The state of the meeting (Swift <c>RecordingState</c> of <c>meetingRecordingState</c>).</summary>
public enum MeetingState
{
    Idle,
    Recording,
    Processing,
    Success,
    Error,
}

/// <summary>One live meeting session on the Diduny Cloud WebSocket (the <see cref="CloudRealtimeClient"/> surface).</summary>
public interface IMeetingRealtimeSession
{
    event Action<IReadOnlyList<RealtimeToken>>? TokensReceived;

    event Action<RealtimeSegmentBoundary>? SegmentBoundaryReceived;

    event Action<RealtimeConnectionStatus>? StatusChanged;

    /// <summary>The pre-connect buffer dropped audio (<see cref="CloudRealtimeClient.DidDropAudio"/>).</summary>
    bool DidDropAudio { get; }

    Task ConnectAsync(RealtimeSessionOptions options);

    /// <summary>16 kHz mono s16le. Any thread; must not block.</summary>
    void SendAudio(ReadOnlySpan<byte> chunk);

    Task<RealtimeFinalizeResult> FinalizeAsync(RealtimeFinalizeProfile profile);

    Task DisconnectAsync();
}

/// <summary>Diduny Cloud for meetings: the session, usage, cleanup and new realtime sessions.</summary>
public interface IMeetingCloud
{
    /// <summary>Signed in and the cached usage allows cloud transcription (Swift
    /// <c>UsageService.canOfferCloudTranscription</c>). False: Record only.</summary>
    bool CanOfferCloudTranscription { get; }

    void PrefetchAccessToken();

    IMeetingRealtimeSession CreateRealtimeSession();

    /// <summary>POST /api/v1/transcriptions/clean; the raw text on any failure. Never throws except on cancel.</summary>
    Task<string> CleanAsync(string rawText, IReadOnlyList<string> fillerWords, CancellationToken cancellationToken);
}

/// <summary>The after-Stop queue (Swift <c>RecordingQueueService</c>, journal <c>processing_queue.json</c>): whole-file
/// cloud transcription with speaker labels through <c>/api/v1/transcriptions</c> or <c>/api/v1/jobs</c>.</summary>
public interface IMeetingTranscriptionQueue
{
    /// <summary>Queues <paramref name="recordingId"/>; false when the queue refused it (said why on the row).
    /// <paramref name="textIfItFails"/>: the live text, saved when the job fails or cannot run.</summary>
    bool Enqueue(Guid recordingId, QueueJournalEntry.QueueAction action, string? textIfItFails = null);
}

/// <summary>Copy and paste of the final transcript. A normal copy (spec 03 section 1.2), not the transient one.</summary>
public interface IMeetingDelivery
{
    int? ForegroundProcessId();

    Task<DeliveryOutcome> CopyAndPasteAsync(string text, bool paste, int? targetProcessId, CancellationToken cancellationToken);
}

/// <summary>The live panel, the tray and the sounds. Called on the controller's thread.</summary>
public interface IMeetingFeedback
{
    /// <summary><paramref name="error"/> is set for <see cref="MeetingState.Error"/>.</summary>
    void ShowState(MeetingState state, DictationMessage? error);

    /// <summary>The final turns (speaker, text) and the provisional tail. The text is shown only, never logged.</summary>
    void ShowLiveText(IReadOnlyList<TimedTranscriptSegment> segments, string provisionalText);

    void ShowLevel(float level);

    void ShowConnectionStatus(RealtimeConnectionStatus status);

    /// <summary>A short message for its duration.</summary>
    void ShowInfo(DictationMessage message);

    /// <summary>A notice that stays until dismissed (Swift <c>showMeetingNotice</c>).</summary>
    void ShowNotice(DictationMessage message);

    /// <summary>"Stopping in N s" in the last 3 s before a silence stop; null hides it.</summary>
    void ShowSilenceCountdown(int? seconds);

    void PlayCompletionSound();

    // P6 S2: meeting translation (spec 11 section 4.4). No-op defaults keep the plain meeting fakes compiling.

    /// <summary>A Translate meeting starts (before its first state change) or its pair changed. The feedback forgets it
    /// when the meeting goes idle.</summary>
    void ShowTranslateMeeting(Translation.TranslateMeetingSession? session)
    {
    }

    /// <summary>The live two-way turns, originals included. The text is shown only, never logged.</summary>
    void ShowTranslateMeetingTurns(IReadOnlyList<Translation.TranslateMeetingTurn> turns)
    {
    }
}

/// <summary>The keyboard engine: Esc ×3 and Ctrl+Alt+B are armed only while a meeting records.</summary>
public interface IMeetingKeyboardHooks
{
    void ActivateEscapeCancel();

    void DeactivateEscapeCancel();

    void RegisterChapterHotkey();

    void UnregisterChapterHotkey();
}

/// <summary>App-wide facts and the keep-awake request.</summary>
public interface IMeetingHost
{
    /// <summary>A dictation or voice translation records or processes (Swift <c>canStartRecording(kind: .meeting)</c>).</summary>
    bool IsAnotherRecordingActive { get; }

    /// <summary><c>SetThreadExecutionState(ES_CONTINUOUS | ES_SYSTEM_REQUIRED)</c>.</summary>
    void BeginKeepAwake();

    void EndKeepAwake();
}

/// <summary>The settings a meeting reads at its start (spec 08 section 9 key names).</summary>
public interface IMeetingSettings
{
    MeetingAudioSource AudioSource { get; }

    double MicGain { get; }

    double SystemGain { get; }

    bool SilenceAutoStopEnabled { get; }

    double SilenceAutoStopSeconds { get; }

    /// <summary><c>meetingRealtimeTranscriptionEnabled</c>.</summary>
    bool RealtimeTranscriptionEnabled { get; }

    bool AutoPaste { get; }

    bool EscapeCancelSaveAudio { get; }

    bool PlaySoundOnCompletion { get; }

    string? PreferredDeviceUid { get; }

    IReadOnlyList<string> FillerWords { get; }

    IReadOnlyList<string> SpeechLanguageHints { get; }
}
