using Diduny.Win.Core.Dictation;
using Diduny.Win.Core.Library;
using Diduny.Win.Core.Meetings;
using Diduny.Win.Core.Realtime;
using Diduny.Win.Core.Settings;
using Diduny.Win.Core.Time;

namespace Diduny.Win.Core.Tests.Meetings;

/// <summary>Monotonic and wall clock in one; tests advance both together.</summary>
internal sealed class MeetingTestClock : IMonotonicClock, IWallClock
{
    public static readonly DateTimeOffset Start = new(2026, 12, 3, 11, 0, 0, TimeSpan.Zero);

    public double Now { get; private set; } = 1000;

    public DateTimeOffset UtcNow => Start.AddSeconds(Now - 1000);

    public void Advance(double seconds) => Now += seconds;
}

/// <summary>Runs the work at once on the caller's thread.</summary>
internal sealed class InlineMeetingWorkQueue : IMeetingWorkQueue
{
    public void Enqueue(Action work) => work();

    public bool Drain(TimeSpan timeout) => true;
}

internal sealed class FakeMeetingAudioSource : IMeetingAudioSource
{
    public event Action<MeetingAudioBlock>? Block;

    public event Action<MeetingSourceStatus>? StatusChanged;

    public Exception? StartError { get; set; }

    public bool Started { get; private set; }

    public bool Stopped { get; private set; }

    public bool Disposed { get; private set; }

    public Task StartAsync(CancellationToken cancellationToken)
    {
        if (StartError is { } error)
        {
            return Task.FromException(error);
        }

        Started = true;
        return Task.CompletedTask;
    }

    public Task StopAsync()
    {
        Stopped = true;
        return Task.CompletedTask;
    }

    public void Dispose() => Disposed = true;

    public void Emit(float[] samples) => Block?.Invoke(new MeetingAudioBlock(samples));

    public void Raise(MeetingSourceStatus status) => StatusChanged?.Invoke(status);
}

internal sealed class FakeMeetingAudioSources : IMeetingAudioSources
{
    public FakeMeetingAudioSource System { get; private set; } = new();

    public FakeMeetingAudioSource Microphone { get; private set; } = new();

    public Exception? MicrophoneStartError { get; set; }

    public string? RequestedMicrophone { get; private set; }

    public IMeetingAudioSource CreateSystemAudio() => System = new FakeMeetingAudioSource();

    public IMeetingAudioSource CreateMicrophone(string? preferredDeviceId)
    {
        RequestedMicrophone = preferredDeviceId;
        return Microphone = new FakeMeetingAudioSource { StartError = MicrophoneStartError };
    }
}

internal sealed class FakePowerEvents : IPowerEvents
{
    public event Action? Suspending;

    public event Action? Resumed;

    public void Suspend() => Suspending?.Invoke();

    public void Resume() => Resumed?.Invoke();

    public void Dispose()
    {
    }
}

internal sealed class FakeMeetingSession : IMeetingRealtimeSession
{
    public event Action<IReadOnlyList<RealtimeToken>>? TokensReceived;

    public event Action<RealtimeSegmentBoundary>? SegmentBoundaryReceived;

    public event Action<RealtimeConnectionStatus>? StatusChanged;

    public bool DidDropAudio { get; set; }

    public Exception? ConnectError { get; set; }

    public RealtimeSessionOptions? Options { get; private set; }

    public long AudioBytes { get; private set; }

    public bool FinishedSignal { get; set; } = true;

    public RealtimeFinalizeProfile? FinalizeProfile { get; private set; }

    public int Disconnects { get; private set; }

    public Task ConnectAsync(RealtimeSessionOptions options)
    {
        Options = options;
        return ConnectError is { } error ? Task.FromException(error) : Task.CompletedTask;
    }

    public void SendAudio(ReadOnlySpan<byte> chunk) => AudioBytes += chunk.Length;

    public Task<RealtimeFinalizeResult> FinalizeAsync(RealtimeFinalizeProfile profile)
    {
        FinalizeProfile = profile;
        return Task.FromResult(new RealtimeFinalizeResult(profile.Name, FinishedSignal, 10, 0, 0, !FinishedSignal, true));
    }

    public Task DisconnectAsync()
    {
        Disconnects += 1;
        return Task.CompletedTask;
    }

    public void Say(string text, string? speaker = null, int startMs = 0, bool isFinal = true) =>
        TokensReceived?.Invoke([new RealtimeToken(text, isFinal, speaker, startMs, startMs + 500)]);

    /// <summary>P6 S2: one batch of tokens as the proxy sends them.</summary>
    public void Send(params RealtimeToken[] tokens) => TokensReceived?.Invoke(tokens);

    public void Status(RealtimeConnectionStatus status) => StatusChanged?.Invoke(status);

    public void Boundary() => SegmentBoundaryReceived?.Invoke(RealtimeSegmentBoundary.Endpoint);
}

internal sealed class FakeMeetingCloud : IMeetingCloud
{
    public bool CanOfferCloudTranscription { get; set; } = true;

    public int Prefetches { get; private set; }

    public List<FakeMeetingSession> Sessions { get; } = [];

    public FakeMeetingSession Session => Sessions[^1];

    public Exception? NextConnectError { get; set; }

    public List<string> CleanCalls { get; } = [];

    public void PrefetchAccessToken() => Prefetches += 1;

    public IMeetingRealtimeSession CreateRealtimeSession()
    {
        var session = new FakeMeetingSession { ConnectError = NextConnectError };
        Sessions.Add(session);
        return session;
    }

    public Task<string> CleanAsync(string rawText, IReadOnlyList<string> fillerWords, CancellationToken cancellationToken)
    {
        CleanCalls.Add(rawText);
        return Task.FromResult("cleaned " + rawText);
    }
}

internal sealed class FakeTranscriptionQueue : IMeetingTranscriptionQueue
{
    public bool Accepts { get; set; } = true;

    public List<(Guid Id, QueueJournalEntry.QueueAction Action, string? Fallback)> Items { get; } = [];

    public bool Enqueue(Guid recordingId, QueueJournalEntry.QueueAction action, string? textIfItFails = null)
    {
        if (Accepts)
        {
            Items.Add((recordingId, action, textIfItFails));
        }

        return Accepts;
    }

    /// <summary>P6: every after-Stop request seen. Accepted as the P3 surface did, plus any action when
    /// <see cref="AcceptsRequests"/>.</summary>
    public List<(Guid Id, MeetingQueueRequest Request)> Requests { get; } = [];

    public bool AcceptsRequests { get; set; }

    public bool Enqueue(Guid recordingId, MeetingQueueRequest request)
    {
        Requests.Add((recordingId, request));
        if (request.Action == MeetingQueueAction.TranscribeDiarize && request.Parts is null
            && request.EngineOverride is null or MeetingEngineIds.DidunyCloud)
        {
            return Enqueue(recordingId, QueueJournalEntry.QueueAction.TranscribeDiarize, request.TextIfItFails);
        }

        return AcceptsRequests && Accepts;
    }
}

internal sealed class FakeMeetingDelivery : IMeetingDelivery

{
    public List<(string Text, bool Paste, int? Target)> Deliveries { get; } = [];

    public int? ForegroundProcessId() => 42;

    public Task<DeliveryOutcome> CopyAndPasteAsync(string text, bool paste, int? targetProcessId, CancellationToken cancellationToken)
    {
        Deliveries.Add((text, paste, targetProcessId));
        return Task.FromResult(paste ? DeliveryOutcome.Pasted : DeliveryOutcome.Copied);
    }
}

internal sealed class FakeMeetingFeedback : IMeetingFeedback
{
    private readonly Lock gate = new();

    public List<MeetingState> States { get; } = [];

    public DictationMessage? LastError { get; private set; }

    public List<DictationMessage> Infos { get; } = [];

    public List<DictationMessage> Notices { get; } = [];

    public List<int?> Countdowns { get; } = [];

    public List<RealtimeConnectionStatus> Statuses { get; } = [];

    public string LiveText { get; private set; } = string.Empty;

    public int Sounds { get; private set; }

    public IEnumerable<string> InfoKeys => Infos.Select(i => i.Key);

    public void ShowState(MeetingState state, DictationMessage? error)
    {
        lock (gate)
        {
            States.Add(state);
            LastError = error ?? LastError;
        }
    }

    public void ShowLiveText(IReadOnlyList<TimedTranscriptSegment> segments, string provisionalText) =>
        LiveText = string.Concat(segments.Select(s => s.Text)) + provisionalText;

    public void ShowLevel(float level)
    {
    }

    public void ShowConnectionStatus(RealtimeConnectionStatus status) => Statuses.Add(status);

    public void ShowInfo(DictationMessage message)
    {
        lock (gate)
        {
            Infos.Add(message);
        }
    }

    public void ShowNotice(DictationMessage message) => Notices.Add(message);

    public void ShowSilenceCountdown(int? seconds) => Countdowns.Add(seconds);

    public void PlayCompletionSound() => Sounds += 1;
}

internal sealed class FakeMeetingKeyboard : IMeetingKeyboardHooks
{
    public bool EscapeActive { get; private set; }

    public bool ChapterActive { get; private set; }

    public void ActivateEscapeCancel() => EscapeActive = true;

    public void DeactivateEscapeCancel() => EscapeActive = false;

    public void RegisterChapterHotkey() => ChapterActive = true;

    public void UnregisterChapterHotkey() => ChapterActive = false;
}

internal sealed class FakeMeetingHost : IMeetingHost
{
    public bool IsAnotherRecordingActive { get; set; }

    public bool KeepAwakeHeld { get; private set; }

    public void BeginKeepAwake() => KeepAwakeHeld = true;

    public void EndKeepAwake() => KeepAwakeHeld = false;
}

internal sealed class FakeMeetingSettings : IMeetingSettings
{
    public MeetingAudioSource AudioSource { get; set; } = MeetingAudioSource.SystemPlusMicrophone;

    public double MicGain { get; set; } = 1.0;

    public double SystemGain { get; set; } = 0.3;

    public bool SilenceAutoStopEnabled { get; set; }

    public double SilenceAutoStopSeconds { get; set; } = 60;

    public bool RealtimeTranscriptionEnabled { get; set; } = true;

    public bool AutoPaste { get; set; } = true;

    public bool EscapeCancelSaveAudio { get; set; } = true;

    public bool PlaySoundOnCompletion { get; set; } = true;

    public string? PreferredDeviceUid { get; set; } = "usb-mic";

    public IReadOnlyList<string> FillerWords { get; set; } = ["um"];

    public IReadOnlyList<string> SpeechLanguageHints { get; set; } = ["uk", "en"];
}

/// <summary>Blocks the delay until the test lets it pass; never completes by itself.</summary>
internal sealed class HeldDelays
{
    public Task Delay(TimeSpan wait, CancellationToken cancellationToken) => Task.Delay(Timeout.Infinite, cancellationToken);
}

internal static class MeetingAudio
{
    public const int BlockFrames = 1600;

    public static float[] Tone(int frames = BlockFrames, float amplitude = 0.2f) =>
        [.. Enumerable.Range(0, frames).Select(i => amplitude * (float)Math.Sin(i * 2 * Math.PI * 220 / 16000))];

    public static float[] Silence(int frames = BlockFrames) => new float[frames];

    /// <summary>Writes a 16 kHz mono 16-bit WAV of <paramref name="seconds"/> at a constant 0.05.</summary>
    public static string WriteChunk(string path, double seconds, int sampleRate = 16000)
    {
        var frames = (int)(seconds * sampleRate);
        var samples = Enumerable.Repeat((short)(0.05 * short.MaxValue), frames).ToArray();
        var bytes = new byte[samples.Length * 2];
        Buffer.BlockCopy(samples, 0, bytes, 0, bytes.Length);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, [.. MeetingWav.Header(bytes.Length, 1, sampleRate), .. bytes]);
        return path;
    }

    /// <summary>Sets the header's data size to 0, as a killed writer leaves it.</summary>
    public static void ZeroDataSize(string path)
    {
        var bytes = File.ReadAllBytes(path);
        bytes[40] = bytes[41] = bytes[42] = bytes[43] = 0;
        bytes[4] = bytes[5] = bytes[6] = bytes[7] = 0;
        File.WriteAllBytes(path, bytes);
    }
}
