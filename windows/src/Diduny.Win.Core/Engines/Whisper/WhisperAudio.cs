using System.Buffers.Binary;

namespace Diduny.Win.Core.Engines.Whisper;

/// <summary>The WAV is not 16 kHz mono 16-bit PCM (P9 adds other formats).</summary>
public sealed class UnsupportedAudioFormatException() : Exception("unsupported audio format");

// Port of: AudioConverter (Diduny/Core/Whisper/AudioConverter.swift), only the 16 kHz mono s16 path (spec 10 §9.3).
/// <summary>Reads a dictation WAV (16 kHz mono s16le, <c>Pcm16WavWriter</c>) as Whisper's float samples.</summary>
public static class WhisperAudio
{
    public const int SampleRate = 16_000;

    public static float[] ReadWav(string path) => ReadWav(File.ReadAllBytes(path));

    public static float[] ReadWav(ReadOnlySpan<byte> wav)
    {
        if (wav.Length < 12 || !wav[..4].SequenceEqual("RIFF"u8) || !wav.Slice(8, 4).SequenceEqual("WAVE"u8))
        {
            throw new UnsupportedAudioFormatException();
        }

        var offset = 12;
        var formatOk = false;
        while (offset + 8 <= wav.Length)
        {
            var id = wav.Slice(offset, 4);
            var size = (int)Math.Min(BinaryPrimitives.ReadUInt32LittleEndian(wav.Slice(offset + 4, 4)), int.MaxValue);
            var body = offset + 8;
            if (id.SequenceEqual("fmt "u8))
            {
                if (size < 16 || body + 16 > wav.Length)
                {
                    throw new UnsupportedAudioFormatException();
                }

                var fmt = wav.Slice(body, 16);
                var tag = BinaryPrimitives.ReadUInt16LittleEndian(fmt);
                var channels = BinaryPrimitives.ReadUInt16LittleEndian(fmt[2..]);
                var rate = BinaryPrimitives.ReadUInt32LittleEndian(fmt[4..]);
                var bits = BinaryPrimitives.ReadUInt16LittleEndian(fmt[14..]);
                formatOk = tag is 1 or 0xFFFE && channels == 1 && rate == SampleRate && bits == 16;
                if (!formatOk)
                {
                    throw new UnsupportedAudioFormatException();
                }
            }
            else if (id.SequenceEqual("data"u8))
            {
                if (!formatOk)
                {
                    throw new UnsupportedAudioFormatException();
                }

                // A writer killed before it patched the header leaves a size of 0 or too large: read to the end.
                var available = wav.Length - body;
                var length = size == 0 || size > available ? available : size;
                return Pcm16ToFloat(wav.Slice(body, length & ~1));
            }

            offset = body + size + (size & 1);
        }

        throw new UnsupportedAudioFormatException();
    }

    /// <summary>s16le → float, divided by 32768.</summary>
    public static float[] Pcm16ToFloat(ReadOnlySpan<byte> pcm16)
    {
        var samples = new float[pcm16.Length / 2];
        for (var i = 0; i < samples.Length; i++)
        {
            samples[i] = BinaryPrimitives.ReadInt16LittleEndian(pcm16.Slice(i * 2, 2)) / 32768f;
        }

        return samples;
    }
}
