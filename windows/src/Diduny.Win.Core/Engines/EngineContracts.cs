using Diduny.Win.Core.Meetings;

namespace Diduny.Win.Core.Engines;

// Port of: STTJob (Diduny/Core/Providers/EngineCapabilities.swift)
public enum SttJob { Dictation, DictationTranslation, Meeting, MeetingTranslation, File }

// Port of: EngineReadiness (Diduny/Core/Providers/EngineReadiness.swift)
public enum EngineReadinessState { Ready, NeedsKey, NotDownloaded, UnsupportedHardware, SignedOut, NoQuota, Unavailable }

public sealed record EngineReadiness(EngineReadinessState State, long? DownloadBytes = null);

// Engine ids are MeetingEngineIds constants. ModelId: Whisper model name or ElevenLabs model id.
public sealed record EngineChoice(string EngineId, string? ModelId = null);

public sealed record EngineRequest(string? Language, bool TranslateToEnglish, string? Prompt);

public sealed record EngineSegment(string Text, double StartSeconds, double EndSeconds);

public sealed record EngineTranscript(string Text, IReadOnlyList<EngineSegment> Segments, string EngineId, string? ModelId);

// Port of: MeetingSwitchMachine.SwitchFailure (Diduny/Core/Providers/MeetingSwitchMachine.swift)
public enum EngineFailure { NoInternet, NoModel, NoQuota, SignedOut, NeedsKey, TimedOut, Other }

public sealed class EngineFailureException(EngineFailure failure) : Exception(failure.ToString())
{
    public EngineFailure Failure { get; } = failure;
}

/// <summary>Transcribes a finished 16 kHz mono 16-bit WAV.</summary>
public interface IBatchTranscriber
{
    Task<EngineTranscript> TranscribeAsync(string wavPath, EngineRequest request, IProgress<double>? progress, CancellationToken cancellationToken);
}

/// <summary>Live text from 16 kHz mono s16le audio. Committed text only grows; provisional is a full snapshot of the tail.</summary>
public interface ILiveTranscriber : IAsyncDisposable
{
    event Action<string, string>? TextChanged; // (committed, provisional)

    event Action<EngineFailure>? Failed;

    Task StartAsync(EngineRequest request, CancellationToken cancellationToken);

    void Append(ReadOnlyMemory<byte> pcm16);

    Task<string> FinishAsync(TimeSpan tailCap, CancellationToken cancellationToken);

    Task CancelAsync();
}

public interface ITranscriptionEngines
{
    EngineReadiness Readiness(string engineId, SttJob job);

    EngineChoice DefaultFor(SttJob job);

    /// <summary>Null when the engine has no live text for this job (after Stop only).</summary>
    ILiveTranscriber? CreateLive(EngineChoice choice, SttJob job);

    IBatchTranscriber? Batch(EngineChoice choice);
}
