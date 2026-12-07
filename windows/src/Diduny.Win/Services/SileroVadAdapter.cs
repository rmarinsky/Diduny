using Diduny.Win.Core.Dictation.Silence;
using Diduny.Win.Native.Whisper;

namespace Diduny.Win.Services;

/// <summary>
/// The Silero VAD context (spec 10 section 2.2) as Core's <see cref="ISileroVad"/>: model <c>ggml-silero-v6.2.0.bin</c>
/// next to the exe, loaded through the whisper.cpp binding. Dictation's "Stop after silence" and the meeting silence
/// stop (spec 11 section 8) each create their own context.
/// </summary>
internal sealed class SileroVadAdapter(SileroVad vad) : ISileroVad
{
    /// <summary>A new context; null when the model is missing or fails to load (the caller's fall-back decides).</summary>
    public static SileroVadAdapter? Create()
    {
        var vad = SileroVad.TryLoad(Path.Combine(AppContext.BaseDirectory, SileroVad.ModelFileName));
        return vad is null ? null : new SileroVadAdapter(vad);
    }

    public IReadOnlyList<float>? DetectSpeech(ReadOnlySpan<float> samples)
    {
        var probabilities = vad.Detect(samples);
        return probabilities.Length == 0 && !samples.IsEmpty ? null : probabilities;
    }

    public void Dispose() => vad.Dispose();
}
