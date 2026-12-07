using Diduny.Win.Core.Realtime;

namespace Diduny.Win.Core.Dictation.Output;

/// <summary>What <see cref="DictationController"/> hands a live session at Start.</summary>
/// <param name="TranslationTarget">The voice translation's target; null for dictation.</param>
/// <param name="StartConsumer">Today's realtime audio sink of the session the recording started with.</param>
/// <param name="StopStart">Today's stop of that session (finalize, no microphone tail): the tail of the first cut.</param>
/// <param name="CloudOptions">The realtime options of that session; a switch back to Diduny Cloud connects with them.</param>
/// <param name="LanguageHints">The hints of the recording (audio upload fallbacks).</param>
/// <param name="ShowLiveText">The panel's live text (final, provisional).</param>
/// <param name="ShowStatus">The panel's connection status.</param>
public sealed record DictationLiveStart(
    DictationMode Mode,
    string? TranslationTarget,
    Action<byte[]> StartConsumer,
    Func<Task<RealtimeSessionStopResult>> StopStart,
    Func<Task> CancelStart,
    RealtimeSessionOptions CloudOptions,
    IReadOnlyList<string> LanguageHints,
    Action<string, string> ShowLiveText,
    Action<RealtimeConnectionStatus> ShowStatus);

/// <summary>What a live session decided at Stop.</summary>
/// <param name="Realtime">The realtime result, or the composed text of a switched recording.</param>
/// <param name="SwitchedText">Text for an output picked during the recording or a spoken command; null keeps the session's
/// own result.</param>
/// <param name="OwnEngine">A part ran on an engine other than Diduny Cloud: no server cleanup, no spoken commands, no
/// audio upload.</param>
/// <param name="ProducedOriginal">The pasted text is the spoken words (spoken commands may run).</param>
public sealed record DictationLiveResult(RealtimeSessionStopResult Realtime, string? SwitchedText, bool OwnEngine, bool ProducedOriginal);

/// <summary>The live panel extras of one recording: engine switch, output picker, spoken translation commands.</summary>
public interface IDictationLiveSession
{
    /// <summary>The capture pipe's realtime sink (capture thread): through the engine fan-out.</summary>
    void Deliver(byte[] chunk);

    /// <summary>Live tokens of the start session (controller thread). The session shows the panel text.</summary>
    void ProcessTokens(IReadOnlyList<RealtimeToken> tokens);

    /// <summary>The recorder runs (true) or stopped (false): the pickers are live only while recording.</summary>
    void SetRecording(bool recording);

    /// <summary>Stop: finishes the engines. Before a pick it is <paramref name="todayStop"/>.</summary>
    Task<RealtimeSessionStopResult> StopEnginesAsync(Func<Task<RealtimeSessionStopResult>> todayStop);

    /// <summary>Stop: the switched parts, the spoken command and the picked output, over the recorded samples.</summary>
    Task<DictationLiveResult> ResultAsync(RealtimeSessionStopResult realtime, short[] samples, CancellationToken cancellationToken);

    /// <summary>Cancel: nothing is finished or kept.</summary>
    Task CancelAsync();
}

/// <summary>Creates the live session of a recording. The default has none: today's flow.</summary>
public interface IDictationLiveOptions
{
    IDictationLiveSession? Begin(DictationLiveStart start);
}

public sealed class NoDictationLiveOptions : IDictationLiveOptions
{
    public static readonly NoDictationLiveOptions Instance = new();

    public IDictationLiveSession? Begin(DictationLiveStart start) => null;
}
