using Diduny.Win.Core.Logging;

namespace Diduny.Win.Native.Whisper;

// Port of: the whisper VAD calls of SilenceAutoStopMonitor (Diduny/Core/Services/SilenceAutoStopMonitor.swift)
/// <summary>
/// Silero VAD from whisper.cpp (spec 10 §2.2): 1 thread, no GPU. Keeps its LSTM state between calls, so feed it
/// consecutive 512-sample frames (32 ms at 16 kHz mono). Not thread safe: call it from one worker.
/// </summary>
public sealed unsafe class SileroVad : IDisposable
{
    /// <summary>The Mac resource name (<c>ggml-silero-v6.2.0.bin</c>).</summary>
    public const string ModelFileName = "ggml-silero-v6.2.0.bin";

    public const int FrameSize = 512;

    private nint vad;

    private SileroVad(nint vad) => this.vad = vad;

    /// <summary>Null when the file is missing or fails to load (the Mac returns nil: the feature is off).</summary>
    public static SileroVad? TryLoad(string modelPath)
    {
        if (!File.Exists(modelPath))
        {
            Log.Audio.Error($"Silence monitor unavailable: VAD model missing");
            return null;
        }

        var handle = WhisperNative.VadInit(modelPath);
        if (handle == 0)
        {
            Log.Audio.Error($"Silence monitor unavailable: VAD model failed to load");
            return null;
        }

        return new SileroVad(handle);
    }

    /// <summary>Speech probabilities (0...1) for <paramref name="samples"/>, one per 512-sample window; empty on a
    /// failure.</summary>
    public float[] Detect(ReadOnlySpan<float> samples)
    {
        ObjectDisposedException.ThrowIf(vad == 0, this);
        if (samples.IsEmpty)
        {
            return [];
        }

        fixed (float* ptr = samples)
        {
            if (WhisperNative.VadDetect(vad, ptr, samples.Length) == 0)
            {
                return [];
            }
        }

        var count = WhisperNative.VadProbabilityCount(vad);
        var probs = WhisperNative.VadProbabilities(vad);
        return count <= 0 || probs == null ? [] : new ReadOnlySpan<float>(probs, count).ToArray();
    }

    public void Dispose()
    {
        if (vad != 0)
        {
            WhisperNative.VadFree(vad);
            vad = 0;
        }
    }
}
