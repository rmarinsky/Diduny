using System.Globalization;

namespace Diduny.Win.Core.Realtime;

// Port of: RealtimeToken (Diduny/Core/Models/RealtimeTranscription.swift)
/// <summary>One token of the realtime stream. Non-final tokens are provisional and can change.</summary>
public sealed record RealtimeToken
{
    public RealtimeToken(
        string text,
        bool isFinal,
        string? speaker = null,
        int startMs = 0,
        int endMs = 0,
        string? language = null,
        string? sourceLanguage = null,
        string? translationStatus = null)
    {
        Id = Guid.NewGuid();
        Text = text;
        IsFinal = isFinal;
        Speaker = speaker;
        StartMs = startMs;
        EndMs = endMs;
        Language = language;
        SourceLanguage = sourceLanguage;
        TranslationStatus = translationStatus;
    }

    public Guid Id { get; init; }

    public string Text { get; init; }

    public bool IsFinal { get; init; }

    public string? Speaker { get; init; }

    public int StartMs { get; init; }

    public int EndMs { get; init; }

    public string? Language { get; init; }

    public string? SourceLanguage { get; init; }

    public string? TranslationStatus { get; init; }

    /// <summary>Translated output rather than spoken words (<c>translation</c>, <c>translated</c> or <c>target</c>).</summary>
    public bool IsTranslationOutput => TranslationStatus?.ToLowerInvariant() is "translation" or "translated" or "target";
}

// Port of: TranscriptSegment (Diduny/Core/Models/RealtimeTranscription.swift)
public sealed class TranscriptSegment
{
    private readonly List<RealtimeToken> tokens;

    public TranscriptSegment(string? speaker = null, IEnumerable<RealtimeToken>? tokens = null, int startMs = 0)
    {
        Id = Guid.NewGuid();
        Speaker = speaker;
        this.tokens = [.. tokens ?? []];
        Text = string.Concat(this.tokens.Select(t => t.Text));
        StartMs = startMs;
    }

    public Guid Id { get; }

    public string? Speaker { get; set; }

    public IReadOnlyList<RealtimeToken> Tokens => tokens;

    /// <summary>Concatenated token text, kept up to date by <see cref="Append"/> (not re-joined on each read).</summary>
    public string Text { get; private set; }

    public int StartMs { get; set; }

    public bool IsFinal => tokens.All(t => t.IsFinal);

    /// <summary><c>MM:SS</c> of <see cref="StartMs"/>.</summary>
    public string Timestamp
    {
        get
        {
            var totalSeconds = StartMs / 1000;
            return string.Create(CultureInfo.InvariantCulture, $"{totalSeconds / 60:00}:{totalSeconds % 60:00}");
        }
    }

    public void Append(RealtimeToken token)
    {
        tokens.Add(token);
        Text += token.Text;
    }
}

// Port of: RealtimeConnectionStatus (Diduny/Core/Models/RealtimeTranscription.swift)
/// <summary>The session state the app shows. Swift's <c>.failed(String)</c> carries a reason kind here instead of
/// English text, so the UI can show a localized message and the logs stay free of server text.</summary>
public abstract record RealtimeConnectionStatus
{
    private RealtimeConnectionStatus()
    {
    }

    public static readonly RealtimeConnectionStatus Disconnected = new DisconnectedStatus();
    public static readonly RealtimeConnectionStatus Connecting = new ConnectingStatus();
    public static readonly RealtimeConnectionStatus Connected = new ConnectedStatus();

    public static RealtimeConnectionStatus Reconnecting(int attempt) => new ReconnectingStatus(attempt);

    public static RealtimeConnectionStatus Failed(RealtimeFailureReason reason) => new FailedStatus(reason);

    public sealed record DisconnectedStatus : RealtimeConnectionStatus;

    public sealed record ConnectingStatus : RealtimeConnectionStatus;

    public sealed record ConnectedStatus : RealtimeConnectionStatus;

    public sealed record ReconnectingStatus(int Attempt) : RealtimeConnectionStatus;

    public sealed record FailedStatus(RealtimeFailureReason Reason) : RealtimeConnectionStatus;
}

public enum RealtimeFailureReason
{
    /// <summary>The proxy sent <c>{"error": "..."}</c>.</summary>
    ProxyError,

    /// <summary>The engine sent <c>error_code</c> / <c>error_message</c>.</summary>
    EngineError,

    /// <summary>HTTP 402: the cloud quota is used up.</summary>
    UsageLimit,

    /// <summary>HTTP 426: this app version is below the proxy minimum.</summary>
    UpgradeRequired,

    /// <summary>A 401 again after one refresh: the user must sign in again.</summary>
    SessionExpired,

    /// <summary>Three reconnect attempts failed.</summary>
    ReconnectExhausted,
}

// Port of: RealtimeSegmentBoundary (Diduny/Core/Models/RealtimeTranscription.swift)
public enum RealtimeSegmentBoundary
{
    /// <summary><c>&lt;end&gt;</c>, a <c>finished</c> frame, or a 1001 close.</summary>
    Endpoint,

    /// <summary><c>&lt;fin&gt;</c>, the answer to <c>finalize</c>.</summary>
    Finalize,
}

// Port of: RealtimeFinalizeProfile (Diduny/Core/Models/RealtimeTranscription.swift)
public sealed record RealtimeFinalizeProfile(string Name, int ControlMessageDelayMs, double TimeoutSeconds, double QuietWindowSeconds)
{
    public static readonly RealtimeFinalizeProfile Safe = new("safe", 350, 5.0, 0.35);

    /// <summary>Callers flush the mic tail before finalizing, so no delay is needed between the two frames.</summary>
    public static readonly RealtimeFinalizeProfile DictationFast = new("dictation_fast", 0, 1.2, 0.18);
}

// Port of: RealtimeFinalizeResult (Diduny/Core/Models/RealtimeTranscription.swift)
public sealed record RealtimeFinalizeResult(
    string ProfileName,
    bool DidReceiveFinishedSignal,
    int DurationMs,
    int TokensAfterFinalize,
    int CharactersAfterFinalize,
    bool TimedOut,
    bool QuietWindowReached)
{
    public static readonly RealtimeFinalizeResult Skipped = new("skipped", false, 0, 0, 0, false, true);
}

// Port of: RealtimeSessionStopResult (Diduny/Core/Models/RealtimeTranscription.swift)
public sealed record RealtimeSessionStopResult(
    string Text,
    string PreFinalizeText,
    string? OptimisticCleanedText,
    RealtimeFinalizeResult FinalizeResult)
{
    public static readonly RealtimeSessionStopResult Empty = new(string.Empty, string.Empty, null, RealtimeFinalizeResult.Skipped);

    /// <summary>Spoken words of a translation session, used when the output is switched.</summary>
    public string OriginalText { get; init; } = string.Empty;

    /// <summary>Cleaned text the proxy pushed with <c>finished</c>; replaces the cleanup HTTP call.</summary>
    public string? ServerCleanedText { get; init; }

    public bool DidReceiveFinalization => FinalizeResult.DidReceiveFinishedSignal;

    public bool TextChangedAfterFinalize => Text.Trim() != PreFinalizeText.Trim();
}

// Port of: RealtimeAudioConfig (Diduny/Core/Models/RealtimeTranscription.swift)
public sealed record RealtimeAudioConfig(string AudioFormat, int SampleRate, int NumChannels)
{
    /// <summary>s16le, 16 kHz, mono: 100 ms = 3200 bytes.</summary>
    public static readonly RealtimeAudioConfig DefaultPcm16kMono = new("s16le", 16000, 1);
}

// Port of: RealtimeTranslationConfig (Diduny/Core/Models/RealtimeTranscription.swift)
public abstract record RealtimeTranslationConfig
{
    private RealtimeTranslationConfig()
    {
    }

    public sealed record TwoWay(string LanguageA, string LanguageB) : RealtimeTranslationConfig;

    public sealed record OneWay(string TargetLanguage) : RealtimeTranslationConfig;
}
