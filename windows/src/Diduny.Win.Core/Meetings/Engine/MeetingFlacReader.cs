using Diduny.Win.Core.Engines.Switch;
using Diduny.Win.Core.Meetings.Speakers;

namespace Diduny.Win.Core.Meetings.Engine;

/// <summary>
/// The saved meeting audio as a 16-bit mono WAV, so the after-Stop queue can slice a meeting and run a local engine on
/// it (spec 11 section 3.4). FLAC is decoded with the shared <see cref="FlacReader"/> (the speaker labels read the
/// tracks file with it too). No Mac counterpart (the Mac reads its audio with AVAudioFile).
/// </summary>
public static class MeetingFlacReader
{
    /// <summary>The meeting's audio as a 16-bit PCM WAV: a WAV file as it is, a FLAC file decoded; mono is kept, more
    /// channels are averaged to mono.</summary>
    public static byte[] ReadAsWav(string path)
    {
        var bytes = File.ReadAllBytes(path);
        if (bytes.Length >= 4 && bytes[0] == 'R' && bytes[1] == 'I' && bytes[2] == 'F' && bytes[3] == 'F')
        {
            return bytes;
        }

        return WavSlice.WavFile(DecodeMono(bytes));
    }

    /// <summary>All samples, channels averaged to mono. Only 16-bit streams (what a meeting writes).</summary>
    public static short[] DecodeMono(byte[] flac)
    {
        ArgumentNullException.ThrowIfNull(flac);
        using var reader = new FlacReader(new MemoryStream(flac, writable: false));
        if (reader.BitsPerSample != 16)
        {
            throw new InvalidDataException("Only 16-bit FLAC is read.");
        }

        var channels = reader.Channels;
        var output = new List<short>((int)Math.Min(reader.TotalSamples, int.MaxValue / 2));
        while (reader.ReadFrame() is { } block)
        {
            for (var i = 0; i < block[0].Length; i++)
            {
                var sum = 0;
                for (var c = 0; c < channels; c++)
                {
                    sum += block[c][i];
                }

                output.Add((short)Math.Clamp(sum / channels, short.MinValue, short.MaxValue));
            }
        }

        return [.. output];
    }
}
