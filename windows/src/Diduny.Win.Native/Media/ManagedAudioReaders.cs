using System.Buffers.Binary;
using Concentus;
using Concentus.Oggfile;
using Diduny.Win.Core.Batches;
using NVorbis;

namespace Diduny.Win.Native.Media;

/// <summary>The container found by the first bytes of a file (spec 14 section 5.2 step 6).</summary>
internal enum MediaSignature { Unknown, OggVorbis, OggOpus, Aiff, Wav }

/// <summary>
/// The managed fallbacks of spec 14 section 5.3, used when Media Foundation cannot open a file or is missing (Windows N
/// without the Media Feature Pack, Q97): Ogg Vorbis (NVorbis, MIT), Ogg Opus (Concentus BSD-3 + Concentus.Oggfile,
/// MIT), AIFF PCM (own big-endian reader) and RIFF WAV PCM or float (own reader, so WAV also works on N).
/// </summary>
internal static class ManagedAudioReaders
{
    private const int ChunkFrames = 16384;

    public static MediaSignature Sniff(string path)
    {
        var head = new byte[64];
        int read;
        using (var stream = File.OpenRead(path))
        {
            read = stream.ReadAtLeast(head, head.Length, throwOnEndOfStream: false);
        }

        var span = head.AsSpan(0, read);
        if (span.Length >= 12 && span[..4].SequenceEqual("FORM"u8) && (span[8..12].SequenceEqual("AIFF"u8) || span[8..12].SequenceEqual("AIFC"u8)))
        {
            return MediaSignature.Aiff;
        }

        if (span.Length >= 12 && span[..4].SequenceEqual("RIFF"u8) && span[8..12].SequenceEqual("WAVE"u8))
        {
            return MediaSignature.Wav;
        }

        if (span.Length >= 36 && span[..4].SequenceEqual("OggS"u8))
        {
            // The first page holds one packet: its header follows the segment table.
            var segments = span[26];
            var packet = 27 + segments;
            if (packet + 8 <= span.Length)
            {
                if (span.Slice(packet, 8).SequenceEqual("OpusHead"u8))
                {
                    return MediaSignature.OggOpus;
                }

                if (span[packet] == 1 && span.Slice(packet + 1, 6).SequenceEqual("vorbis"u8))
                {
                    return MediaSignature.OggVorbis;
                }
            }
        }

        return MediaSignature.Unknown;
    }

    public static void Decode(MediaSignature signature, string path, PreparedWavSink sink)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16);
        switch (signature)
        {
            case MediaSignature.OggVorbis:
                DecodeVorbis(stream, sink);
                break;
            case MediaSignature.OggOpus:
                DecodeOpus(stream, sink);
                break;
            case MediaSignature.Aiff:
                DecodeAiff(stream, sink);
                break;
            case MediaSignature.Wav:
                DecodeWav(stream, sink);
                break;
            default:
                throw new MediaPreparationException(MediaPreparationFailure.UnsupportedFormat);
        }
    }

    private static void DecodeVorbis(Stream stream, PreparedWavSink sink)
    {
        using var reader = new VorbisReader(stream, closeOnDispose: false);
        if (reader.Channels < 1)
        {
            throw new MediaPreparationException(MediaPreparationFailure.NoAudioTrack);
        }

        sink.Begin(reader.SampleRate, reader.Channels);
        var buffer = new float[ChunkFrames * reader.Channels];
        int count;
        while ((count = reader.ReadSamples(buffer, 0, buffer.Length)) > 0)
        {
            sink.Write(buffer.AsSpan(0, count - (count % reader.Channels)));
        }
    }

    private static void DecodeOpus(Stream stream, PreparedWavSink sink)
    {
        // Opus always decodes at 48 kHz; the decoder down-mixes a stereo stream to mono.
        const int rate = 48000;
        var decoder = OpusCodecFactory.CreateDecoder(rate, 1);
        var reader = new OpusOggReadStream(decoder, stream);
        sink.Begin(rate, 1);
        var buffer = new float[ChunkFrames];
        while (reader.HasNextPacket)
        {
            var packet = reader.DecodeNextPacket();
            if (packet is null)
            {
                if (reader.LastError is not null)
                {
                    throw new MediaPreparationException(MediaPreparationFailure.ExtractionFailed, "opus");
                }

                continue;
            }

            for (var offset = 0; offset < packet.Length; offset += buffer.Length)
            {
                var n = Math.Min(buffer.Length, packet.Length - offset);
                for (var i = 0; i < n; i++)
                {
                    buffer[i] = packet[offset + i] / 32768f;
                }

                sink.Write(buffer.AsSpan(0, n));
            }
        }
    }

    // AIFF and AIFC ("NONE" or "sowt"): 8, 16, 24 or 32-bit integer PCM. Other AIFC codecs: UnsupportedFormat.
    private static void DecodeAiff(Stream stream, PreparedWavSink sink)
    {
        Span<byte> header = stackalloc byte[12];
        stream.ReadExactly(header);
        var isAifc = header[8..12].SequenceEqual("AIFC"u8);
        int channels = 0, bits = 0, rate = 0;
        var littleEndian = false;
        Span<byte> chunk = stackalloc byte[8];
        while (stream.ReadAtLeast(chunk, 8, throwOnEndOfStream: false) == 8)
        {
            var id = chunk[..4];
            var size = BinaryPrimitives.ReadUInt32BigEndian(chunk[4..]);
            var next = stream.Position + size + (size & 1);
            if (id.SequenceEqual("COMM"u8))
            {
                var comm = new byte[Math.Min(size, 64u)];
                stream.ReadExactly(comm);
                channels = BinaryPrimitives.ReadInt16BigEndian(comm.AsSpan(0, 2));
                bits = BinaryPrimitives.ReadInt16BigEndian(comm.AsSpan(6, 2));
                rate = (int)Math.Round(ReadExtended(comm.AsSpan(8, 10)));
                if (isAifc)
                {
                    var compression = comm.AsSpan(18, 4);
                    littleEndian = compression.SequenceEqual("sowt"u8);
                    if (!compression.SequenceEqual("NONE"u8) && !littleEndian)
                    {
                        throw new MediaPreparationException(MediaPreparationFailure.UnsupportedFormat);
                    }
                }
            }
            else if (id.SequenceEqual("SSND"u8))
            {
                if (channels < 1 || bits is not (8 or 16 or 24 or 32))
                {
                    throw new MediaPreparationException(MediaPreparationFailure.UnsupportedFormat);
                }

                Span<byte> offsets = stackalloc byte[8];
                stream.ReadExactly(offsets);
                stream.Seek(BinaryPrimitives.ReadUInt32BigEndian(offsets), SeekOrigin.Current);
                var dataBytes = Math.Min((long)size - 8, stream.Length - stream.Position);
                sink.Begin(rate, channels);
                ReadPcm(stream, dataBytes, channels, bits, bigEndian: !littleEndian, isFloat: false, sink);
                return;
            }

            stream.Position = next;
        }

        throw new MediaPreparationException(MediaPreparationFailure.NoAudioTrack);
    }

    // RIFF WAV: PCM (8, 16, 24, 32-bit), IEEE float 32-bit, or WAVE_FORMAT_EXTENSIBLE with one of them.
    private static void DecodeWav(Stream stream, PreparedWavSink sink)
    {
        Span<byte> header = stackalloc byte[12];
        stream.ReadExactly(header);
        int channels = 0, bits = 0, rate = 0, format = 0;
        Span<byte> chunk = stackalloc byte[8];
        while (stream.ReadAtLeast(chunk, 8, throwOnEndOfStream: false) == 8)
        {
            var id = chunk[..4];
            var size = BinaryPrimitives.ReadUInt32LittleEndian(chunk[4..]);
            var next = stream.Position + size + (size & 1);
            if (id.SequenceEqual("fmt "u8))
            {
                var fmt = new byte[Math.Min(size, 64u)];
                stream.ReadExactly(fmt);
                format = BinaryPrimitives.ReadUInt16LittleEndian(fmt);
                channels = BinaryPrimitives.ReadUInt16LittleEndian(fmt.AsSpan(2));
                rate = (int)BinaryPrimitives.ReadUInt32LittleEndian(fmt.AsSpan(4));
                bits = BinaryPrimitives.ReadUInt16LittleEndian(fmt.AsSpan(14));
                if (format == 0xFFFE && fmt.Length >= 26)
                {
                    format = BinaryPrimitives.ReadUInt16LittleEndian(fmt.AsSpan(24)); // first two bytes of the sub-format GUID
                }
            }
            else if (id.SequenceEqual("data"u8))
            {
                var isFloat = format == 3 && bits == 32;
                if (channels < 1 || !(isFloat || (format == 1 && bits is 8 or 16 or 24 or 32)))
                {
                    throw new MediaPreparationException(MediaPreparationFailure.UnsupportedFormat);
                }

                // A header never rewritten (size 0 or past the end): read to the end of the file.
                var available = stream.Length - stream.Position;
                var dataBytes = size == 0 || size > available ? available : size;
                sink.Begin(rate, channels);
                ReadPcm(stream, dataBytes, channels, bits, bigEndian: false, isFloat, sink, unsigned8: true);
                return;
            }

            stream.Position = next;
        }

        throw new MediaPreparationException(MediaPreparationFailure.NoAudioTrack);
    }

    private static void ReadPcm(Stream stream, long dataBytes, int channels, int bits, bool bigEndian, bool isFloat, PreparedWavSink sink, bool unsigned8 = false)
    {
        var bytesPerSample = bits / 8;
        var frameBytes = bytesPerSample * channels;
        var raw = new byte[ChunkFrames * frameBytes];
        var samples = new float[ChunkFrames * channels];
        var remaining = dataBytes - (dataBytes % frameBytes);
        while (remaining > 0)
        {
            var want = (int)Math.Min(raw.Length, remaining);
            var got = stream.ReadAtLeast(raw.AsSpan(0, want), want, throwOnEndOfStream: false);
            got -= got % frameBytes;
            if (got <= 0)
            {
                break;
            }

            var count = got / bytesPerSample;
            for (var i = 0; i < count; i++)
            {
                samples[i] = ToFloat(raw.AsSpan(i * bytesPerSample, bytesPerSample), bits, bigEndian, isFloat, unsigned8);
            }

            sink.Write(samples.AsSpan(0, count));
            remaining -= got;
        }
    }

    private static float ToFloat(ReadOnlySpan<byte> b, int bits, bool bigEndian, bool isFloat, bool unsigned8)
    {
        if (isFloat)
        {
            return bigEndian ? BinaryPrimitives.ReadSingleBigEndian(b) : BinaryPrimitives.ReadSingleLittleEndian(b);
        }

        return bits switch
        {
            8 => unsigned8 ? (b[0] - 128) / 128f : (sbyte)b[0] / 128f,
            16 => (bigEndian ? BinaryPrimitives.ReadInt16BigEndian(b) : BinaryPrimitives.ReadInt16LittleEndian(b)) / 32768f,
            24 => (bigEndian ? (b[0] << 24) | (b[1] << 16) | (b[2] << 8) : (b[2] << 24) | (b[1] << 16) | (b[0] << 8)) / 2147483648f,
            _ => (bigEndian ? BinaryPrimitives.ReadInt32BigEndian(b) : BinaryPrimitives.ReadInt32LittleEndian(b)) / 2147483648f,
        };
    }

    // The 80-bit IEEE 754 extended sample rate of the AIFF COMM chunk.
    internal static double ReadExtended(ReadOnlySpan<byte> b)
    {
        var exponent = ((b[0] & 0x7F) << 8) | b[1];
        var mantissa = BinaryPrimitives.ReadUInt64BigEndian(b[2..]);
        if (exponent == 0 && mantissa == 0)
        {
            return 0;
        }

        var value = mantissa * Math.Pow(2, exponent - 16383 - 63);
        return (b[0] & 0x80) != 0 ? -value : value;
    }
}
