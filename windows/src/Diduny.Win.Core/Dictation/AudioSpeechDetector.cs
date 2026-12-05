namespace Diduny.Win.Core.Dictation;

// Port of: AudioSpeechDetector (Diduny/Core/Services/CloudTranscriptionService.swift)
/// <summary>
/// A cheap energy test for "is there speech at all" (spec 01 section 1.7). Frames of 320 samples (20 ms at 16 kHz);
/// a frame is voiced when its RMS is at least 0.0015 and its peak at least 0.015. Speech = at least 9 voiced frames
/// (0.18 s) and a run of at least 4 voiced frames in a row. A last frame shorter than half a frame is ignored.
/// </summary>
public static class AudioSpeechDetector
{
    public const int FrameSize = 320;
    public const int SampleRate = 16_000;
    public const double MinSpeechDurationSeconds = 0.18;
    public const float MinRmsThreshold = 0.0015f;
    public const float MinPeakThreshold = 0.015f;

    /// <summary>ceil(0.18 * 16000 / 320) = 9.</summary>
    public static int MinSpeechFrames => Math.Max(1, (int)Math.Ceiling(MinSpeechDurationSeconds * SampleRate / FrameSize));

    /// <summary>max(3, 9 / 2) = 4.</summary>
    public static int MinConsecutiveFrames => Math.Max(3, MinSpeechFrames / 2);

    /// <summary>s16le bytes, 16 kHz mono. An odd last byte is ignored.</summary>
    public static bool HasSpeechInPcm16(ReadOnlySpan<byte> data)
    {
        if (data.Length < 2)
        {
            return false;
        }

        var samples = new float[data.Length / 2];
        for (var i = 0; i < samples.Length; i++)
        {
            var bits = (ushort)(data[2 * i] | (data[(2 * i) + 1] << 8));
            samples[i] = (short)bits / 32768f;
        }

        return DetectSpeech(samples);
    }

    /// <summary>16-bit samples, 16 kHz mono (the dictation WAV).</summary>
    public static bool HasSpeech(ReadOnlySpan<short> samples)
    {
        var floats = new float[samples.Length];
        for (var i = 0; i < samples.Length; i++)
        {
            floats[i] = samples[i] / 32768f;
        }

        return DetectSpeech(floats);
    }

    public static bool DetectSpeech(ReadOnlySpan<float> samples)
    {
        if (samples.IsEmpty)
        {
            return false;
        }

        var voicedFrames = 0;
        var longestRun = 0;
        var currentRun = 0;
        var frames = 0;
        for (var frameStart = 0; frameStart < samples.Length; frameStart += FrameSize)
        {
            var frameEnd = Math.Min(frameStart + FrameSize, samples.Length);
            var count = frameEnd - frameStart;
            if (count < FrameSize / 2)
            {
                break;
            }

            frames += 1;
            var sumSquares = 0f;
            var peak = 0f;
            for (var i = frameStart; i < frameEnd; i++)
            {
                var sample = samples[i];
                sumSquares += sample * sample;
                peak = MathF.Max(peak, MathF.Abs(sample));
            }

            var rms = MathF.Sqrt(sumSquares / count);
            if (rms >= MinRmsThreshold && peak >= MinPeakThreshold)
            {
                voicedFrames += 1;
                currentRun += 1;
                longestRun = Math.Max(longestRun, currentRun);
            }
            else
            {
                currentRun = 0;
            }
        }

        return frames > 0 && voicedFrames >= MinSpeechFrames && longestRun >= MinConsecutiveFrames;
    }
}
