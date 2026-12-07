using Diduny.Win.Core.Library;
using Diduny.Win.Core.Realtime;

namespace Diduny.Win.Core.Dictation;

// The platform pieces of the dictation flow (spec 01 section 2). The app layer writes adapters for them
// (WASAPI, SendInput, the edge panel, the keyboard hook); tests use fakes.

/// <summary>The state of one dictation (Swift <c>RecordingState</c>).</summary>
public enum DictationState
{
    Idle,
    Recording,
    Processing,
    Success,
    Error,
}

/// <summary>What a <see cref="DictationController"/> records (Swift <c>RecordingMode.voice</c> / <c>.translation</c>).</summary>
public enum DictationMode
{
    /// <summary>Dictation: the spoken words.</summary>
    Voice,

    /// <summary>Instant voice translation (spec 02 section 1.A): the words translated into one target.</summary>
    Translation,
}

/// <summary>What a voice translation reads at its start (spec 02 section 1.A "Target language").</summary>
public interface IVoiceTranslationSettings
{
    /// <summary>Settings > Modes > Translation "Into" (<c>effectiveDictationTranslationTargetLanguage</c>).</summary>
    string TargetLanguage { get; }

    /// <summary><c>translationLanguageHints(for: resolveTranslationLanguagePair())</c>: Your languages plus the pair.</summary>
    IReadOnlyList<string> LanguageHints { get; }
}

/// <summary>Result of <see cref="IMicrophoneSource.StartAsync"/>.</summary>
/// <param name="Device">The device that records (stored on the library row).</param>
/// <param name="UsedFallback">The preferred device was missing or failed; another one records.</param>
/// <param name="FallbackIsSystemDefault">The fallback is the system default: the stored preference is cleared.</param>
public sealed record MicrophoneStartResult(RecordingDeviceInfo Device, bool UsedFallback = false, bool FallbackIsSystemDefault = false);

/// <summary>Microphone access is off in Windows privacy settings. Shown as "Microphone access required".</summary>
public sealed class MicrophoneAccessDeniedException : Exception
{
    public MicrophoneAccessDeniedException()
        : base("Microphone access denied")
    {
    }

    public MicrophoneAccessDeniedException(string message)
        : base(message)
    {
    }

    public MicrophoneAccessDeniedException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}

/// <summary>No capture device at all. Shown as "No microphone found. Please connect a microphone."</summary>
public sealed class NoMicrophoneException : Exception
{
    public NoMicrophoneException()
        : base("No microphone")
    {
    }

    public NoMicrophoneException(string message)
        : base(message)
    {
    }

    public NoMicrophoneException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}

// Port of: the AudioRecorderService surface that AppDelegate+Recording uses (start with fallback, stop, cancel,
// onRealtimeAudioData, audioLevel, device-lost notification).
/// <summary>
/// WASAPI capture, resampled to 16 kHz mono s16le (spec 01 section 3.3). Events may come on any thread; the
/// controller posts to its own thread. Only one capture at a time.
/// </summary>
public interface IMicrophoneSource
{
    /// <summary>One chunk of 16 kHz mono s16le (about 100 ms). The bytes belong to the receiver.</summary>
    event Action<byte[]>? AudioChunk;

    /// <summary>The meter level 0...1 (<c>AudioLevel.Normalized</c>).</summary>
    event Action<float>? LevelChanged;

    /// <summary>The recording device went away mid-recording.</summary>
    event Action? DeviceLost;

    /// <summary>
    /// Resolves the device (preferred id, else the system default; on a start failure the fallbacks of spec 01
    /// section 2.1 step 10) and starts the capture. Throws <see cref="MicrophoneAccessDeniedException"/>,
    /// <see cref="NoMicrophoneException"/>, <see cref="TimeoutException"/> (5 s hardware timeout) or another
    /// exception; <see cref="OperationCanceledException"/> when cancelled.
    /// </summary>
    Task<MicrophoneStartResult> StartAsync(string? preferredDeviceId, CancellationToken cancellationToken);

    /// <summary>Stops: delivers the tail that was filling at Stop (at most 100 ms) through <see cref="AudioChunk"/>,
    /// then completes. No chunk follows.</summary>
    Task StopAsync();

    /// <summary>Stops at once, without the tail. Safe when not running.</summary>
    void Cancel();
}

/// <summary>What <see cref="IDictationDelivery.CopyAndPasteAsync"/> did (spec 01 section 3.4).</summary>
public enum DeliveryOutcome
{
    /// <summary>Auto-paste is off: the text is on the clipboard only.</summary>
    Copied,

    /// <summary>Ctrl+V was sent to the expected process.</summary>
    Pasted,

    /// <summary>Another process came to the front: copied, not pasted.</summary>
    ForegroundChanged,

    /// <summary>The target runs elevated (UIPI): copied, not pasted; the app shows the "Press Ctrl+V" toast.</summary>
    CopiedOnlyElevated,

    /// <summary>The clipboard could not be opened after the retries.</summary>
    ClipboardFailed,

    /// <summary><c>SendInput</c> sent fewer than 4 events.</summary>
    SendInputFailed,
}

// Port of: the ClipboardService surface of the dictation (copy transient, paste(expectedProcessIdentifier:),
// sendShortcut) and NSWorkspace.frontmostApplication.
public interface IDictationDelivery
{
    /// <summary>The process id of the foreground window now; null when unknown.</summary>
    int? ForegroundProcessId();

    /// <summary>Copies <paramref name="text"/> out of clipboard history, then (when <paramref name="paste"/>) waits
    /// 15 ms and sends Ctrl+V only into <paramref name="targetProcessId"/>.</summary>
    Task<DeliveryOutcome> CopyAndPasteAsync(string text, bool paste, int? targetProcessId, CancellationToken cancellationToken);

    /// <summary>Force submit: Enter, or Ctrl+Enter for an allow-listed app (DECISIONS v4).</summary>
    Task SendSubmitKeyAsync(int? targetProcessId, CancellationToken cancellationToken);
}

/// <summary>The live panel, the tray and the sounds. Called on the controller's thread.</summary>
public interface IDictationFeedback
{
    /// <summary>A new state. <paramref name="error"/> is set for <see cref="DictationState.Error"/>,
    /// <paramref name="resultText"/> for <see cref="DictationState.Success"/>.</summary>
    void ShowState(DictationState state, DictationMessage? error, string? resultText);

    /// <summary>Live text: the final part and the provisional tail (shown lighter).</summary>
    void ShowLiveText(string finalText, string provisionalText);

    void ShowLevel(float level);

    /// <summary>Connected, Reconnecting(n), Failed(reason), Disconnected.</summary>
    void ShowConnectionStatus(RealtimeConnectionStatus status);

    /// <summary>A short message for <see cref="DictationMessage.Duration"/>.</summary>
    void ShowInfo(DictationMessage message);

    /// <summary>The warning line under the live panel (microphone fallback); null clears it.</summary>
    void ShowWarning(DictationMessage? message);

    void PlayCompletionSound();

    /// <summary>P5 S2: "Stopping in %llds" under the live text; null hides it (spec 10 section 2.2).</summary>
    void ShowSilenceCountdown(int? secondsLeft)
    {
    }
}

// Port of: EscapeCancelService/ForceSubmitService activate/deactivate and PushToTalkService.resetHandsFreeMode.
/// <summary>The keyboard engine. The controller turns Esc cancel and Force submit on only while it records.</summary>
public interface IDictationKeyboardHooks
{
    void ActivateEscapeCancel();

    void DeactivateEscapeCancel();

    void ActivateForceSubmit();

    void DeactivateForceSubmit();

    void ResetHandsFreeMode();

    /// <summary>P5 S2: the hold-to-record key is down and its recording started (Swift <c>isHoldingToRecord</c>).
    /// Stop after silence keeps recording while it is.</summary>
    bool IsHoldingToRecord => false;
}

/// <summary>App-wide facts and the keep-awake request.</summary>
public interface IDictationHost
{
    /// <summary>Another mode (voice translation, meeting) records or processes (Swift <c>canStartRecording</c>).</summary>
    bool IsAnotherModeActive { get; }

    /// <summary>The app quits in a moment to install an update.</summary>
    bool IsRestartingForUpdate { get; }

    /// <summary><c>SetThreadExecutionState(ES_CONTINUOUS | ES_SYSTEM_REQUIRED)</c>.</summary>
    void BeginKeepAwake();

    void EndKeepAwake();
}

/// <summary>The settings the dictation reads (spec 08 section 9 key names).</summary>
public interface IDictationSettings
{
    bool AutoPaste { get; }

    bool EscapeCancelSaveAudio { get; }

    bool PlaySoundOnCompletion { get; }

    MessageFormattingMode MessageFormattingMode { get; }

    /// <summary><c>preferredDeviceUID</c>; null = system default. Cleared when the fallback is the default.</summary>
    string? PreferredDeviceUid { get; set; }

    IReadOnlyList<string> FillerWords { get; }

    /// <summary>"Languages you speak", sent as strict <c>language_hints</c>.</summary>
    IReadOnlyList<string> SpeechLanguageHints { get; }
}

/// <summary>One realtime WebSocket session (the <see cref="CloudRealtimeClient"/> surface).</summary>
public interface IDictationRealtimeSession
{
    event Action<IReadOnlyList<RealtimeToken>>? TokensReceived;

    event Action<RealtimeConnectionStatus>? StatusChanged;

    string? ServerCleanedText { get; }

    Task ConnectAsync(RealtimeSessionOptions options);

    void SendAudio(ReadOnlySpan<byte> chunk);

    Task<RealtimeFinalizeResult> FinalizeAsync(RealtimeFinalizeProfile profile);

    Task DisconnectAsync();
}

/// <summary>Diduny Cloud: session, HTTP transcription, cleanup and new realtime sessions.</summary>
public interface IDictationCloud
{
    bool IsSignedIn { get; }

    /// <summary>Starts a token refresh in the background, so a needed refresh overlaps the audio setup.</summary>
    void PrefetchAccessToken();

    /// <summary>POST /api/v1/transcriptions with filler words (the server also cleans). Throws
    /// <see cref="Net.UsageLimitExceededException"/> on 402, <see cref="Net.TranscriptionException"/> otherwise.</summary>
    Task<string> TranscribeAsync(byte[] audio, IReadOnlyList<string> fillerWords, IReadOnlyList<string> languageHints, CancellationToken cancellationToken);

    /// <summary>POST /api/v1/transcriptions with <c>mode: "translate"</c> and a one-way config into
    /// <paramref name="targetLanguage"/> (Swift <c>translateAndTranscribe</c>). Throws like <see cref="TranscribeAsync"/>.</summary>
    Task<string> TranslateAsync(byte[] audio, string targetLanguage, IReadOnlyList<string> languageHints, CancellationToken cancellationToken);

    /// <summary>POST /api/v1/transcriptions/clean; the raw text on any failure. Never throws except on cancel.</summary>
    Task<string> CleanAsync(string rawText, IReadOnlyList<string> fillerWords, TimeSpan timeout, CancellationToken cancellationToken);

    /// <summary>The local lexicon pass (protected words). Identity until the vocabulary port (P5).</summary>
    string LocalLexiconPostprocess(string text);

    IDictationRealtimeSession CreateRealtimeSession();
}
