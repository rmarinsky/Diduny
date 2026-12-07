using Diduny.Win.Core.Logging;
using Diduny.Win.Core.Settings;
using Diduny.Win.Core.Time;

namespace Diduny.Win.Core.Dictation.Silence;

/// <summary>
/// Silero VAD over 16 kHz mono float samples (whisper.cpp <c>whisper_vad_detect_speech_no_reset</c>, spec 10 section 2.2).
/// The native binding (S1, <c>Diduny.Win.Native/Whisper/SileroVad.cs</c>) implements it; tests use a fake. Called on
/// one worker thread at a time.
/// </summary>
public interface ISileroVad : IDisposable
{
    /// <summary>One speech probability per 512-sample frame of <paramref name="samples"/> (a multiple of 512 long);
    /// null when the detection failed.</summary>
    IReadOnlyList<float>? DetectSpeech(ReadOnlySpan<float> samples);
}

/// <summary>One recording's "Stop after silence" monitor.</summary>
public interface ISilenceMonitor
{
    /// <summary>16 kHz mono s16le PCM from the capture thread. Never blocks.</summary>
    void Append(byte[] pcm16);

    /// <summary>Stops the decisions and logs the counts of this recording (no audio, no text).</summary>
    void Finish();
}

/// <summary>Creates the monitor of a recording, or null when the mode's switch is off or the VAD model is missing.</summary>
public interface ISilenceMonitorFactory
{
    /// <param name="onDecision">Called on a worker thread, in order, only when the decision changes.</param>
    ISilenceMonitor? Create(DictationMode mode, Action<SilenceAutoStopDecision> onDecision);
}

/// <summary>No monitor: the feature is off (the default of <see cref="DictationControllerDependencies"/>).</summary>
public sealed class NoSilenceMonitors : ISilenceMonitorFactory
{
    public static readonly NoSilenceMonitors Instance = new();

    public ISilenceMonitor? Create(DictationMode mode, Action<SilenceAutoStopDecision> onDecision) => null;
}

// Port of: AppDelegate.startDictationSilenceMonitor (Diduny/App/AppDelegate+SilenceAutoStop.swift), the settings part:
// each mode has its own "Stop after silence" (SettingsStorage.silenceAutoStop(for:)).
/// <summary>Reads the mode's switch and seconds, then builds a <see cref="SilenceAutoStopMonitor"/> over a new VAD.</summary>
/// <param name="createVad">A new VAD context; null when the model file or the native library is missing.</param>
public sealed class SettingsSilenceMonitorFactory(SettingsStore settings, Func<ISileroVad?> createVad, IWallClock? clock = null) : ISilenceMonitorFactory
{
    public ISilenceMonitor? Create(DictationMode mode, Action<SilenceAutoStopDecision> onDecision)
    {
        var (enabled, seconds) = mode == DictationMode.Translation
            ? (settings.TranslationSilenceAutoStopEnabled, settings.TranslationSilenceAutoStopSeconds)
            : (settings.DictationSilenceAutoStopEnabled, settings.DictationSilenceAutoStopSeconds);
        if (!enabled)
        {
            return null;
        }

        ISileroVad? vad;
        try
        {
            vad = createVad();
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or IOException or InvalidOperationException)
        {
            Log.Audio.Error($"Silence auto-stop: failed to load VAD model {Log.Error(ex)}");
            vad = null;
        }

        if (vad is null)
        {
            Log.Audio.Warning($"Silence auto-stop: silence monitor unavailable");
            return null;
        }

        return new SilenceAutoStopMonitor(vad, TimeSpan.FromSeconds(seconds), onDecision, clock);
    }
}

// Port of: SilenceAutoStopMonitor (Diduny/Core/Services/SilenceAutoStopMonitor.swift)
/// <summary>
/// Runs Silero VAD over 16 kHz mono audio and turns it into "Stop after silence" decisions. Audio arrives on the capture
/// thread; detection runs on a serial worker (never on the WASAPI thread) and each changed decision is delivered, in
/// order, until <see cref="Finish"/> is called. The caller posts the decision to its own thread.
/// </summary>
public sealed class SilenceAutoStopMonitor : ISilenceMonitor
{
    /// <summary>Silero window at 16 kHz (32 ms).</summary>
    public const int FrameSize = 512;

    private readonly ISileroVad vad;
    private readonly Action<SilenceAutoStopDecision> onDecision;
    private readonly IWallClock clock;
    private readonly Lock queueLock = new();
    private Task tail = Task.CompletedTask;
    private volatile bool isFinished;

    // Touched only on the serial worker.
    private readonly SpeechProbabilityGate gate = new();
    private readonly SilenceAutoStopTimer timer;
    private readonly List<float> pending = [];
    private SilenceAutoStopDecision lastDecision = SilenceAutoStopDecision.KeepRecording;
    private int speechFrames;
    private int silenceFrames;
    private float silenceRmsSum;

    public SilenceAutoStopMonitor(ISileroVad vad, TimeSpan timeout, Action<SilenceAutoStopDecision> onDecision, IWallClock? clock = null)
    {
        this.vad = vad;
        this.onDecision = onDecision;
        this.clock = clock ?? SystemWallClock.Instance;
        timer = new SilenceAutoStopTimer(timeout);
        Log.Audio.Info($"Silence auto-stop: timeout={timeout.TotalSeconds}s on={gate.OnThreshold} off={gate.OffThreshold}");
    }

    /// <summary>16 kHz mono s16le PCM, as produced for realtime streaming.</summary>
    public void Append(byte[] pcm16)
    {
        ArgumentNullException.ThrowIfNull(pcm16);
        var samples = new float[pcm16.Length / 2];
        for (var i = 0; i < samples.Length; i++)
        {
            samples[i] = BitConverter.ToInt16(pcm16, i * 2) / 32768f;
        }

        Append(samples);
    }

    /// <summary>16 kHz mono float samples.</summary>
    public void Append(float[] samples)
    {
        ArgumentNullException.ThrowIfNull(samples);
        if (samples.Length == 0 || isFinished)
        {
            return;
        }

        Enqueue(() => Process(samples));
    }

    public void Finish()
    {
        isFinished = true;
        Enqueue(() =>
        {
            var meanRms = silenceFrames > 0 ? silenceRmsSum / silenceFrames : 0;
            var noiseFloorDb = 20 * Math.Log10(Math.Max(meanRms, 0.00001));
            Log.Audio.Info($"Silence auto-stop: speechFrames={speechFrames} silenceFrames={silenceFrames} noiseFloor={(int)noiseFloorDb} dBFS");
            vad.Dispose();
        });
    }

    /// <summary>Completes when the work queued so far has run (tests).</summary>
    public Task IdleAsync()
    {
        lock (queueLock)
        {
            return tail;
        }
    }

    private void Enqueue(Action work)
    {
        lock (queueLock)
        {
            tail = tail.ContinueWith(
                _ =>
                {
                    try
                    {
                        work();
                    }
                    catch (Exception ex)
                    {
                        Log.Audio.Error($"Silence auto-stop: detection failed {Log.Error(ex)}");
                    }
                },
                CancellationToken.None,
                TaskContinuationOptions.None,
                TaskScheduler.Default);
        }
    }

    private void Process(float[] samples)
    {
        if (isFinished)
        {
            return;
        }

        pending.AddRange(samples);
        var usable = pending.Count / FrameSize * FrameSize;
        if (usable == 0)
        {
            return;
        }

        var frames = pending.GetRange(0, usable).ToArray();
        pending.RemoveRange(0, usable);
        if (vad.DetectSpeech(frames) is not { } probabilities)
        {
            return;
        }

        var heardSpeech = false;
        for (var index = 0; index < probabilities.Count; index++)
        {
            if (gate.Update(probabilities[index]))
            {
                heardSpeech = true;
                speechFrames++;
            }
            else
            {
                silenceFrames++;
                var start = index * FrameSize;
                silenceRmsSum += start < frames.Length ? Rms(frames.AsSpan(start, Math.Min(FrameSize, frames.Length - start))) : 0;
            }
        }

        var decision = timer.Update(heardSpeech, clock.UtcNow);
        if (decision == lastDecision)
        {
            return;
        }

        lastDecision = decision;
        if (!isFinished)
        {
            onDecision(decision);
        }
    }

    private static float Rms(ReadOnlySpan<float> frame)
    {
        if (frame.IsEmpty)
        {
            return 0;
        }

        var sum = 0f;
        foreach (var sample in frame)
        {
            sum += sample * sample;
        }

        return MathF.Sqrt(sum / frame.Length);
    }
}
