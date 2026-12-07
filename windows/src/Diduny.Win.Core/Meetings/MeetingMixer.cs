using Diduny.Win.Core.Time;

namespace Diduny.Win.Core.Meetings;

public enum MeetingSourceKind
{
    System,
    Microphone,
}

/// <summary>
/// One output of the mixer, in order: the mono samples for the VAD, the socket and the chunk file, and the two track
/// channels with the mix gains undone (spec 03 section 3.4). <see cref="AllowRotation"/> is false for the final
/// flush at Stop, which stays in the current chunk.
/// </summary>
public sealed record MeetingMixedBlock(float[] Mixed, float[] TrackMic, float[] TrackSystem, bool AllowRotation = true);

// Port of: the mixer of SystemAudioCaptureService (Diduny/Core/Services/SystemAudioCaptureService.swift):
// handleSystemAudio, handleMicrophoneAudio, drainMixedSamples, flushStaleBuffer/flushIfStale, flushRemainingBuffers,
// ungained, rms and checkSilence.
/// <summary>
/// Gain, clip, align and mix of 16 kHz mono float blocks. Not thread-safe: call from one queue (the Mac mixerQueue).
/// </summary>
public sealed class MeetingMixer
{
    /// <summary>A single-source buffer above this flushes alone (0.5 s).</summary>
    public const int FlushThresholdFrames = 8000;

    public const double SilenceTimeoutSeconds = 5.0;

    public const float SilenceRmsThreshold = 0.001f;

    private readonly bool captureMicrophone;
    private readonly float micGain;
    private readonly float systemGain;
    private readonly IMonotonicClock clock;
    private readonly List<float> systemBuffer = [];
    private readonly List<float> micBuffer = [];
    private double lastNonSilentSystem;
    private double lastNonSilentMic;
    private bool didFireSystemSilent;
    private bool didFireMicSilent;

    /// <param name="captureMicrophone">False: System only, system samples go straight out without gain.</param>
    public MeetingMixer(bool captureMicrophone, float micGain, float systemGain, IMonotonicClock clock)
    {
        this.captureMicrophone = captureMicrophone;
        this.micGain = micGain;
        this.systemGain = systemGain;
        this.clock = clock;
        lastNonSilentSystem = clock.Now;
        lastNonSilentMic = clock.Now;
    }

    /// <summary>Mixed blocks, in order.</summary>
    public event Action<MeetingMixedBlock>? Output;

    /// <summary>A source was silent (RMS ≤ 0.001) for 5 s; once until it has sound again. Informational.</summary>
    public event Action<MeetingSourceKind>? SourceSilent;

    public bool CapturesMicrophone => captureMicrophone;

    public void AddSystem(float[] samples)
    {
        CheckSilence(MeetingSourceKind.System, samples);
        if (!captureMicrophone)
        {
            // Mac: no gain in System only. Windows: the system track gets the samples as they are (the Mac undoes a
            // gain that was never applied there).
            Output?.Invoke(new MeetingMixedBlock(samples, [], samples));
            return;
        }

        AppendGained(systemBuffer, samples, systemGain);
        DrainMixedSamples();
        FlushStaleBuffers();
    }

    public void AddMicrophone(float[] samples)
    {
        CheckSilence(MeetingSourceKind.Microphone, samples);
        if (!captureMicrophone)
        {
            return;
        }

        AppendGained(micBuffer, samples, micGain);
        DrainMixedSamples();
        FlushStaleBuffers();
    }

    /// <summary>At Stop: mixes what overlaps, then writes what is left of each source alone, without rotation.</summary>
    public void FlushRemaining()
    {
        var mixCount = Math.Min(systemBuffer.Count, micBuffer.Count);
        if (mixCount > 0)
        {
            EmitMix(mixCount, allowRotation: false);
        }

        if (systemBuffer.Count > 0)
        {
            var rest = Take(systemBuffer, systemBuffer.Count);
            Output?.Invoke(new MeetingMixedBlock(rest, [], captureMicrophone ? Ungained(rest, systemGain) : rest, AllowRotation: false));
        }

        if (micBuffer.Count > 0)
        {
            var rest = Take(micBuffer, micBuffer.Count);
            Output?.Invoke(new MeetingMixedBlock(rest, Ungained(rest, micGain), [], AllowRotation: false));
        }
    }

    /// <summary>The track value of a mixed-in sample: <c>sample / gain</c> when gain &gt; 0.01 and ≠ 1, clipped.</summary>
    public static float[] Ungained(float[] samples, float gain)
    {
        if (gain <= 0.01f || gain == 1f)
        {
            return samples;
        }

        var result = new float[samples.Length];
        for (var i = 0; i < samples.Length; i++)
        {
            result[i] = Math.Clamp(samples[i] / gain, -1f, 1f);
        }

        return result;
    }

    public static float Rms(ReadOnlySpan<float> samples)
    {
        if (samples.IsEmpty)
        {
            return 0;
        }

        double sum = 0;
        foreach (var s in samples)
        {
            sum += s * s;
        }

        return (float)Math.Sqrt(sum / samples.Length);
    }

    private static void AppendGained(List<float> buffer, float[] samples, float gain)
    {
        foreach (var s in samples)
        {
            buffer.Add(Math.Clamp(s * gain, -1f, 1f));
        }
    }

    private void DrainMixedSamples()
    {
        var mixCount = Math.Min(systemBuffer.Count, micBuffer.Count);
        if (mixCount > 0)
        {
            EmitMix(mixCount, allowRotation: true);
        }
    }

    private void EmitMix(int mixCount, bool allowRotation)
    {
        var system = Take(systemBuffer, mixCount);
        var mic = Take(micBuffer, mixCount);
        var mixed = new float[mixCount];
        for (var i = 0; i < mixCount; i++)
        {
            mixed[i] = Math.Clamp(system[i] + mic[i], -1f, 1f);
        }

        Output?.Invoke(new MeetingMixedBlock(mixed, Ungained(mic, micGain), Ungained(system, systemGain), allowRotation));
    }

    private void FlushStaleBuffers()
    {
        if (systemBuffer.Count > FlushThresholdFrames)
        {
            var stale = Take(systemBuffer, systemBuffer.Count);
            Output?.Invoke(new MeetingMixedBlock(stale, [], Ungained(stale, systemGain)));
        }

        if (micBuffer.Count > FlushThresholdFrames)
        {
            var stale = Take(micBuffer, micBuffer.Count);
            Output?.Invoke(new MeetingMixedBlock(stale, Ungained(stale, micGain), []));
        }
    }

    private static float[] Take(List<float> buffer, int count)
    {
        var result = buffer.GetRange(0, count).ToArray();
        buffer.RemoveRange(0, count);
        return result;
    }

    private void CheckSilence(MeetingSourceKind source, float[] samples)
    {
        var now = clock.Now;
        var silent = Rms(samples) <= SilenceRmsThreshold;
        if (source == MeetingSourceKind.System)
        {
            if (!silent)
            {
                lastNonSilentSystem = now;
                didFireSystemSilent = false;
            }
            else if (!didFireSystemSilent && now - lastNonSilentSystem > SilenceTimeoutSeconds)
            {
                didFireSystemSilent = true;
                SourceSilent?.Invoke(source);
            }
        }
        else if (!silent)
        {
            lastNonSilentMic = now;
            didFireMicSilent = false;
        }
        else if (!didFireMicSilent && now - lastNonSilentMic > SilenceTimeoutSeconds)
        {
            didFireMicSilent = true;
            SourceSilent?.Invoke(source);
        }
    }
}
