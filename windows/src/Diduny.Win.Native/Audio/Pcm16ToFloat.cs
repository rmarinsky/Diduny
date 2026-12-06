namespace Diduny.Win.Native.Audio;

/// <summary>
/// The meeting sources give 16 kHz mono float (spec 03 section 3.4); <see cref="Diduny.Win.Core.Audio.Mono16kResampler"/>
/// gives s16le, so its output is scaled to -1...1 here.
/// </summary>
internal static class Pcm16ToFloat
{
    public static float[] Convert(ReadOnlySpan<short> pcm)
    {
        var result = new float[pcm.Length];
        for (var i = 0; i < pcm.Length; i++)
        {
            result[i] = pcm[i] / 32768f;
        }

        return result;
    }
}
