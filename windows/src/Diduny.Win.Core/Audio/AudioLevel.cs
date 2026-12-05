namespace Diduny.Win.Core.Audio;

/// <summary>Port of: AudioLevel (Diduny/Core/Services/AudioLevel.swift). The 0...1 meter level of a buffer: RMS in dB
/// over a 60 dB range, the same mapping the microphone test uses.</summary>
public static class AudioLevel
{
    public static float Normalized(float rms)
    {
        var db = 20 * MathF.Log10(MathF.Max(rms, 0.0001f));
        const float minDb = -60;
        return Math.Clamp((db - minDb) / -minDb, 0, 1);
    }

    public static float Of(ReadOnlySpan<float> samples)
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

        return Normalized((float)Math.Sqrt(sum / samples.Length));
    }

    /// <summary>The level of s16le PCM.</summary>
    public static float OfPcm16(ReadOnlySpan<short> samples)
    {
        if (samples.IsEmpty)
        {
            return 0;
        }

        double sum = 0;
        foreach (var s in samples)
        {
            var f = s / 32768.0;
            sum += f * f;
        }

        return Normalized((float)Math.Sqrt(sum / samples.Length));
    }
}
