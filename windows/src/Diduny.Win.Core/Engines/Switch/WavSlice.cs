using System.Buffers.Binary;
using System.Text;

namespace Diduny.Win.Core.Engines.Switch;

// Port of: DictationSwitchPlan.slice(wav:from:to:) and wavFile(pcm:) (Diduny/Core/Providers/DictationSwitchPlan.swift)
/// <summary>Frames of a 16 kHz mono 16-bit PCM WAV, and the WAV header around raw PCM.</summary>
public static class WavSlice
{
    /// <summary>Frames [start, end) as a new WAV. Null when the data has another layout or the range is empty: the
    /// caller then transcribes the whole recording instead of guessing.</summary>
    public static byte[]? Slice(ReadOnlySpan<byte> wav, int start, int? end)
    {
        if (wav.Length < 12 || Tag(wav, 0) != "RIFF" || Tag(wav, 8) != "WAVE")
        {
            return null;
        }

        var offset = 12;
        var formatOk = false;
        while (offset + 8 <= wav.Length)
        {
            var id = Tag(wav, offset);
            var size = (int)Math.Min(BinaryPrimitives.ReadUInt32LittleEndian(wav[(offset + 4)..]), int.MaxValue - 16);
            var body = offset + 8;
            if (id == "fmt " && size >= 16 && body + 16 <= wav.Length)
            {
                formatOk = U16(wav, body) == 1 && U16(wav, body + 2) == 1
                    && BinaryPrimitives.ReadUInt32LittleEndian(wav[(body + 4)..]) == 16000 && U16(wav, body + 14) == 16;
            }
            else if (id == "data")
            {
                if (!formatOk)
                {
                    return null;
                }

                var available = Math.Min(size, wav.Length - body) / 2;
                var first = Math.Max(0, start);
                var last = Math.Min(end ?? available, available);
                return last > first ? WavFile(wav[(body + (first * 2))..(body + (last * 2))]) : null;
            }

            offset = body + size + (size & 1);
        }

        return null;
    }

    /// <summary>A 44-byte RIFF header (16 kHz, mono, 16-bit) plus <paramref name="pcm"/>.</summary>
    public static byte[] WavFile(ReadOnlySpan<byte> pcm)
    {
        var data = new byte[44 + pcm.Length];
        var span = data.AsSpan();
        Encoding.ASCII.GetBytes("RIFF", span);
        BinaryPrimitives.WriteUInt32LittleEndian(span[4..], (uint)(36 + pcm.Length));
        Encoding.ASCII.GetBytes("WAVEfmt ", span[8..]);
        BinaryPrimitives.WriteUInt32LittleEndian(span[16..], 16);
        BinaryPrimitives.WriteUInt16LittleEndian(span[20..], 1);
        BinaryPrimitives.WriteUInt16LittleEndian(span[22..], 1);
        BinaryPrimitives.WriteUInt32LittleEndian(span[24..], 16000);
        BinaryPrimitives.WriteUInt32LittleEndian(span[28..], 32000);
        BinaryPrimitives.WriteUInt16LittleEndian(span[32..], 2);
        BinaryPrimitives.WriteUInt16LittleEndian(span[34..], 16);
        Encoding.ASCII.GetBytes("data", span[36..]);
        BinaryPrimitives.WriteUInt32LittleEndian(span[40..], (uint)pcm.Length);
        pcm.CopyTo(span[44..]);
        return data;
    }

    /// <summary>A WAV of 16 kHz mono samples.</summary>
    public static byte[] WavFile(ReadOnlySpan<short> samples)
    {
        var pcm = new byte[samples.Length * 2];
        for (var i = 0; i < samples.Length; i++)
        {
            BinaryPrimitives.WriteInt16LittleEndian(pcm.AsSpan(i * 2), samples[i]);
        }

        return WavFile(pcm);
    }

    private static string Tag(ReadOnlySpan<byte> bytes, int at) => Encoding.ASCII.GetString(bytes.Slice(at, 4));

    private static int U16(ReadOnlySpan<byte> bytes, int at) => BinaryPrimitives.ReadUInt16LittleEndian(bytes[at..]);
}
