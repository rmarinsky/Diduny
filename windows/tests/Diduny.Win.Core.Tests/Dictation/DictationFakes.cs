using Diduny.Win.Core.Dictation;
using Diduny.Win.Core.Library;
using Diduny.Win.Core.Realtime;

namespace Diduny.Win.Core.Tests.Dictation;

internal static class Pcm
{
    /// <summary>A 220 Hz tone at about -26 dBFS: speech for the detector.</summary>
    public static byte[] Speech(int samples = 1600) =>
        Bytes(Enumerable.Range(0, samples).Select(i => (short)(1600 * Math.Sin(i * 2 * Math.PI * 220 / 16000))).ToArray());

    public static byte[] Silence(int samples = 1600) => new byte[samples * 2];

    public static byte[] Bytes(short[] samples)
    {
        var bytes = new byte[samples.Length * 2];
        Buffer.BlockCopy(samples, 0, bytes, 0, bytes.Length);
        return bytes;
    }
}

internal sealed class FakeMicrophone : IMicrophoneSource
{
    public static readonly RecordingDeviceInfo Device = new()
    {
        Uid = "mic-1",
        Name = "Test Mic",
        TransportType = "usb",
        SampleRate = 48000,
        ChannelCount = 1,
        WasDefaultRoute = true,
    };

    public event Action<byte[]>? AudioChunk;

    public event Action<float>? LevelChanged;

    public event Action? DeviceLost;

    public TaskCompletionSource<MicrophoneStartResult>? PendingStart { get; set; }

    public Exception? StartError { get; set; }

    public MicrophoneStartResult Result { get; set; } = new(Device);

    /// <summary>Chunks delivered by StopAsync (the 100 ms tail).</summary>
    public List<byte[]> Tail { get; } = [];

    public string? RequestedDevice { get; private set; }

    public int Starts { get; private set; }

    public int Stops { get; private set; }

    public int Cancels { get; private set; }

    public Task<MicrophoneStartResult> StartAsync(string? preferredDeviceId, CancellationToken cancellationToken)
    {
        Starts += 1;
        RequestedDevice = preferredDeviceId;
        if (StartError is { } error)
        {
            return Task.FromException<MicrophoneStartResult>(error);
        }

        if (PendingStart is { } pending)
        {
            cancellationToken.Register(() => pending.TrySetCanceled(cancellationToken));
            return pending.Task;
        }

        return Task.FromResult(Result);
    }

    public Task StopAsync()
    {
        Stops += 1;
        foreach (var chunk in Tail)
        {
            AudioChunk?.Invoke(chunk);
        }

        return Task.CompletedTask;
    }

    public void Cancel() => Cancels += 1;

    public void Emit(byte[] chunk) => AudioChunk?.Invoke(chunk);

    public void EmitLevel(float level) => LevelChanged?.Invoke(level);

    public void LoseDevice() => DeviceLost?.Invoke();
}

internal sealed class FakeDelivery : IDictationDelivery
{
    public int? Foreground { get; set; } = 4242;

    public DeliveryOutcome PasteOutcome { get; set; } = DeliveryOutcome.Pasted;

    public List<(string Text, bool Paste, int? Target)> Deliveries { get; } = [];

    public List<int?> Submits { get; } = [];

    public List<string> Clipboard { get; } = [];

    public int? ForegroundProcessId() => Foreground;

    public Task<DeliveryOutcome> CopyAndPasteAsync(string text, bool paste, int? targetProcessId, CancellationToken cancellationToken)
    {
        Deliveries.Add((text, paste, targetProcessId));
        Clipboard.Add(text);
        return Task.FromResult(paste ? PasteOutcome : DeliveryOutcome.Copied);
    }

    public Task SendSubmitKeyAsync(int? targetProcessId, CancellationToken cancellationToken)
    {
        Submits.Add(targetProcessId);
        return Task.CompletedTask;
    }
}

internal sealed class FakeFeedback : IDictationFeedback
{
    public List<DictationState> States { get; } = [];

    public List<DictationMessage?> Errors { get; } = [];

    public List<string?> Results { get; } = [];

    public List<DictationMessage> Infos { get; } = [];

    public List<DictationMessage?> Warnings { get; } = [];

    public List<(string Final, string Provisional)> LiveText { get; } = [];

    public List<float> Levels { get; } = [];

    public List<RealtimeConnectionStatus> Statuses { get; } = [];

    public int Sounds { get; private set; }

    public IEnumerable<string> InfoKeys => Infos.Select(i => i.Key);

    public void ShowState(DictationState state, DictationMessage? error, string? resultText)
    {
        States.Add(state);
        Errors.Add(error);
        Results.Add(resultText);
    }

    public void ShowLiveText(string finalText, string provisionalText) => LiveText.Add((finalText, provisionalText));

    public void ShowLevel(float level) => Levels.Add(level);

    public void ShowConnectionStatus(RealtimeConnectionStatus status) => Statuses.Add(status);

    public void ShowInfo(DictationMessage message) => Infos.Add(message);

    public void ShowWarning(DictationMessage? message) => Warnings.Add(message);

    public void PlayCompletionSound() => Sounds += 1;

    public List<int?> SilenceCountdowns { get; } = [];

    public void ShowSilenceCountdown(int? secondsLeft) => SilenceCountdowns.Add(secondsLeft);
}

internal sealed class FakeKeyboard : IDictationKeyboardHooks
{
    public List<string> Calls { get; } = [];

    public bool EscapeActive { get; private set; }

    public bool ForceSubmitActive { get; private set; }

    public bool IsHoldingToRecord { get; set; }

    public void ActivateEscapeCancel()
    {
        EscapeActive = true;
        Calls.Add("esc+");
    }

    public void DeactivateEscapeCancel()
    {
        EscapeActive = false;
        Calls.Add("esc-");
    }

    public void ActivateForceSubmit()
    {
        ForceSubmitActive = true;
        Calls.Add("submit+");
    }

    public void DeactivateForceSubmit()
    {
        ForceSubmitActive = false;
        Calls.Add("submit-");
    }

    public void ResetHandsFreeMode() => Calls.Add("handsFree");
}

internal sealed class FakeHost : IDictationHost
{
    public bool IsAnotherModeActive { get; set; }

    public bool IsRestartingForUpdate { get; set; }

    public int KeepAwakeBegins { get; private set; }

    public int KeepAwakeEnds { get; private set; }

    public bool KeepAwakeHeld => KeepAwakeBegins > KeepAwakeEnds;

    public void BeginKeepAwake() => KeepAwakeBegins += 1;

    public void EndKeepAwake() => KeepAwakeEnds += 1;
}

internal sealed class FakeSettings : IDictationSettings
{
    public bool AutoPaste { get; set; } = true;

    public bool EscapeCancelSaveAudio { get; set; } = true;

    public bool PlaySoundOnCompletion { get; set; } = true;

    public MessageFormattingMode MessageFormattingMode { get; set; } = MessageFormattingMode.Chat;

    public string? PreferredDeviceUid { get; set; }

    public IReadOnlyList<string> FillerWords { get; set; } = ["um"];

    public IReadOnlyList<string> SpeechLanguageHints { get; set; } = ["uk", "en"];
}

internal sealed class FakeRealtimeSession : IDictationRealtimeSession
{
    public event Action<IReadOnlyList<RealtimeToken>>? TokensReceived;

    public event Action<RealtimeConnectionStatus>? StatusChanged;

    public string? ServerCleanedText { get; set; }

    public Exception? ConnectError { get; set; }

    public RealtimeSessionOptions? Options { get; private set; }

    public List<byte[]> Audio { get; } = [];

    /// <summary>Runs inside FinalizeAsync (tokens that arrive after finalize).</summary>
    public Action? OnFinalize { get; set; }

    public bool FinishedSignal { get; set; } = true;

    public int Finalizes { get; private set; }

    public int Disconnects { get; private set; }

    public bool HasListeners => TokensReceived is not null;

    public Task ConnectAsync(RealtimeSessionOptions options)
    {
        Options = options;
        return ConnectError is { } error ? Task.FromException(error) : Task.CompletedTask;
    }

    public void SendAudio(ReadOnlySpan<byte> chunk) => Audio.Add(chunk.ToArray());

    public Task<RealtimeFinalizeResult> FinalizeAsync(RealtimeFinalizeProfile profile)
    {
        Finalizes += 1;
        OnFinalize?.Invoke();
        return Task.FromResult(new RealtimeFinalizeResult(profile.Name, FinishedSignal, 10, 0, 0, !FinishedSignal, true));
    }

    public Task DisconnectAsync()
    {
        Disconnects += 1;
        return Task.CompletedTask;
    }

    public void Emit(params RealtimeToken[] tokens) => TokensReceived?.Invoke(tokens);

    public void EmitStatus(RealtimeConnectionStatus status) => StatusChanged?.Invoke(status);
}

internal sealed class FakeCloud : IDictationCloud
{
    public bool IsSignedIn { get; set; } = true;

    public int Prefetches { get; private set; }

    public List<FakeRealtimeSession> Sessions { get; } = [];

    public Func<FakeRealtimeSession> SessionFactory { get; set; } = () => new FakeRealtimeSession();

    public Func<byte[], CancellationToken, Task<string>> Transcribe { get; set; } = (_, _) => Task.FromResult("http text");

    /// <summary>Default: "[clean] " + text.</summary>
    public Func<string, CancellationToken, Task<string>> Clean { get; set; } = (text, _) => Task.FromResult("cleaned " + text);

    public List<byte[]> Uploads { get; } = [];

    public List<string> CleanCalls { get; } = [];

    public List<TimeSpan> CleanTimeouts { get; } = [];

    public FakeRealtimeSession Session => Sessions[^1];

    public void PrefetchAccessToken() => Prefetches += 1;

    public Task<string> TranscribeAsync(byte[] audio, IReadOnlyList<string> fillerWords, IReadOnlyList<string> languageHints, CancellationToken cancellationToken)
    {
        Uploads.Add(audio);
        return Transcribe(audio, cancellationToken);
    }

    public Func<byte[], CancellationToken, Task<string>> Translate { get; set; } = (_, _) => Task.FromResult("http translation");

    /// <summary>Target and hints of each HTTP translation.</summary>
    public List<(string Target, IReadOnlyList<string> Hints)> Translations { get; } = [];

    public Task<string> TranslateAsync(byte[] audio, string targetLanguage, IReadOnlyList<string> languageHints, CancellationToken cancellationToken)
    {
        Uploads.Add(audio);
        Translations.Add((targetLanguage, languageHints));
        return Translate(audio, cancellationToken);
    }

    public Task<string> CleanAsync(string rawText, IReadOnlyList<string> fillerWords, TimeSpan timeout, CancellationToken cancellationToken)
    {
        CleanCalls.Add(rawText);
        CleanTimeouts.Add(timeout);
        return Clean(rawText, cancellationToken);
    }

    public Func<string, string> Lexicon { get; set; } = text => text;

    public string LocalLexiconPostprocess(string text) => Lexicon(text);

    public IDictationRealtimeSession CreateRealtimeSession()
    {
        var session = SessionFactory();
        Sessions.Add(session);
        return session;
    }
}

/// <summary>Short waits (the 80 ms submit) complete at once and are recorded; the auto-reset waits stay pending
/// until <see cref="ReleaseAll"/>.</summary>
internal sealed class FakeDelays
{
    private readonly List<TaskCompletionSource> pending = [];

    public List<TimeSpan> Requested { get; } = [];

    public Task Delay(TimeSpan delay, CancellationToken cancellationToken)
    {
        Requested.Add(delay);
        if (delay < TimeSpan.FromSeconds(1))
        {
            return Task.CompletedTask;
        }

        var tcs = new TaskCompletionSource();
        cancellationToken.Register(() => tcs.TrySetCanceled(cancellationToken));
        pending.Add(tcs);
        return tcs.Task;
    }

    public void ReleaseAll()
    {
        foreach (var tcs in pending.ToList())
        {
            tcs.TrySetResult();
        }

        pending.Clear();
    }
}

internal sealed class FakeTranslationSettings : IVoiceTranslationSettings
{
    public string TargetLanguage { get; set; } = "en";

    public IReadOnlyList<string> LanguageHints { get; set; } = ["uk", "en"];
}
