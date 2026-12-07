using Diduny.Win.Core.Dictation;
using Diduny.Win.Core.Dictation.Silence;

namespace Diduny.Win.Core.Meetings.Engine;

// Port of: the meeting part of SilenceAutoStopService (Diduny/Core/Services/SilenceAutoStopService.swift): Silero VAD
// with the 0.5 on / 0.35 off gate over 512-sample frames (spec 11 section 8).
/// <summary>
/// Speech in a meeting's mixed 16 kHz blocks, for the silence stop. Silero when it loads; when it is missing or a
/// detection fails, the energy detector stands in. Runs on the writer thread, one block at a time.
/// </summary>
public sealed class MeetingSpeechDetector : IDisposable
{
    public const int FrameSize = SilenceAutoStopMonitor.FrameSize;

    private readonly ISileroVad? vad;
    private readonly Func<float[], bool> fallback;
    private readonly SpeechProbabilityGate gate = new();
    private readonly List<float> pending = [];

    public MeetingSpeechDetector(ISileroVad? vad, Func<float[], bool>? fallback = null)
    {
        this.vad = vad;
        this.fallback = fallback ?? (samples => AudioSpeechDetector.DetectSpeech(samples));
    }

    public bool UsesVad => vad is not null;

    /// <summary>True when any whole frame of the block (with what was left of the last one) is speech.</summary>
    public bool IsSpeech(float[] samples)
    {
        ArgumentNullException.ThrowIfNull(samples);
        if (vad is null)
        {
            return fallback(samples);
        }

        pending.AddRange(samples);
        var whole = pending.Count / FrameSize * FrameSize;
        if (whole == 0)
        {
            return gate.IsSpeech;
        }

        var frames = pending.GetRange(0, whole).ToArray();
        pending.RemoveRange(0, whole);
        if (vad.DetectSpeech(frames) is not { } probabilities)
        {
            return fallback(frames);
        }

        var any = false;
        foreach (var probability in probabilities)
        {
            any |= gate.Update(probability);
        }

        return any;
    }

    public void Dispose() => vad?.Dispose();
}
