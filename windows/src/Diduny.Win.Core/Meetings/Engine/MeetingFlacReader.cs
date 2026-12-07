using Diduny.Win.Core.Engines.Switch;

namespace Diduny.Win.Core.Meetings.Engine;

/// <summary>
/// Reads back what <see cref="Audio.FlacWriter"/> writes (16-bit, independent channels, CONSTANT / VERBATIM / FIXED
/// subframes, Rice residuals with escapes), so the after-Stop queue can slice a saved meeting and run a local engine
/// on it (spec 11 section 3.4). Not a general FLAC decoder: LPC subframes and other sample sizes are refused.
/// No Mac counterpart (the Mac reads its audio with AVAudioFile).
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

    /// <summary>All samples, channels averaged to mono.</summary>
    public static short[] DecodeMono(byte[] flac)
    {
        ArgumentNullException.ThrowIfNull(flac);
        if (flac.Length < 42 || flac[0] != 'f' || flac[1] != 'L' || flac[2] != 'a' || flac[3] != 'C')
        {
            throw new InvalidDataException("Not a FLAC stream.");
        }

        var reader = new BitReader(flac, 4);
        long totalSamples = 0;
        var channels = 1;
        var last = false;
        while (!last)
        {
            last = reader.Read(1) == 1;
            var type = (int)reader.Read(7);
            var length = (int)reader.Read(24);
            var body = reader.BytePosition;
            if (type == 0)
            {
                reader.Read(16); // min block
                reader.Read(16); // max block
                reader.Read(24); // min frame
                reader.Read(24); // max frame
                reader.Read(20); // sample rate
                channels = (int)reader.Read(3) + 1;
                var bits = (int)reader.Read(5) + 1;
                if (bits != 16)
                {
                    throw new InvalidDataException("Only 16-bit FLAC is read.");
                }

                totalSamples = (long)reader.Read(36);
            }

            reader.SeekByte(body + length);
        }

        var output = new List<short>((int)Math.Min(totalSamples, int.MaxValue / 2));
        var block = new int[channels][];
        while (reader.BytePosition + 2 < flac.Length && (totalSamples == 0 || output.Count < totalSamples))
        {
            var n = ReadFrameHeader(reader, channels);
            for (var c = 0; c < channels; c++)
            {
                block[c] = ReadSubframe(reader, n);
            }

            reader.AlignToByte();
            reader.Read(16); // CRC-16
            for (var i = 0; i < n; i++)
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

    private static int ReadFrameHeader(BitReader reader, int channels)
    {
        if (reader.Read(14) != 0b11111111111110)
        {
            throw new InvalidDataException("FLAC frame sync lost.");
        }

        reader.Read(1); // reserved
        reader.Read(1); // blocking strategy
        var blockCode = (int)reader.Read(4);
        var rateCode = (int)reader.Read(4);
        var assignment = (int)reader.Read(4);
        var sizeCode = (int)reader.Read(3);
        reader.Read(1);
        if (assignment != channels - 1 || (sizeCode != 0b100 && sizeCode != 0))
        {
            throw new InvalidDataException("Unsupported FLAC frame layout.");
        }

        // UTF-8 coded frame number.
        var lead = (int)reader.Read(8);
        var extra = lead < 0x80 ? 0 : lead >= 0xFE ? 6 : lead >= 0xFC ? 5 : lead >= 0xF8 ? 4 : lead >= 0xF0 ? 3 : lead >= 0xE0 ? 2 : 1;
        for (var i = 0; i < extra; i++)
        {
            reader.Read(8);
        }

        var n = blockCode switch
        {
            1 => 192,
            >= 2 and <= 5 => 576 << (blockCode - 2),
            6 => (int)reader.Read(8) + 1,
            7 => (int)reader.Read(16) + 1,
            >= 8 => 256 << (blockCode - 8),
            _ => throw new InvalidDataException("Reserved FLAC block size."),
        };
        switch (rateCode)
        {
            case 12:
                reader.Read(8);
                break;
            case 13 or 14:
                reader.Read(16);
                break;
            default:
                break;
        }

        reader.Read(8); // CRC-8
        return n;
    }

    private static int[] ReadSubframe(BitReader reader, int n)
    {
        reader.Read(1);
        var type = (int)reader.Read(6);
        if (reader.Read(1) == 1)
        {
            throw new InvalidDataException("Wasted bits are not written by FlacWriter.");
        }

        var x = new int[n];
        if (type == 0)
        {
            Array.Fill(x, reader.ReadSigned(16));
            return x;
        }

        if (type == 1)
        {
            for (var i = 0; i < n; i++)
            {
                x[i] = reader.ReadSigned(16);
            }

            return x;
        }

        if ((type & 0b111000) != 0b001000 || (type & 0b111) > 4)
        {
            throw new InvalidDataException("Only FIXED subframes up to order 4 are read.");
        }

        var order = type & 0b111;
        for (var i = 0; i < order; i++)
        {
            x[i] = reader.ReadSigned(16);
        }

        var residual = ReadResidual(reader, n, order);
        for (var i = order; i < n; i++)
        {
            var r = residual[i - order];
            x[i] = order switch
            {
                0 => r,
                1 => r + x[i - 1],
                2 => r + (2 * x[i - 1]) - x[i - 2],
                3 => r + (3 * x[i - 1]) - (3 * x[i - 2]) + x[i - 3],
                _ => r + (4 * x[i - 1]) - (6 * x[i - 2]) + (4 * x[i - 3]) - x[i - 4],
            };
        }

        return x;
    }

    private static int[] ReadResidual(BitReader reader, int n, int order)
    {
        var method = (int)reader.Read(2);
        var parameterBits = method == 0 ? 4 : method == 1 ? 5 : throw new InvalidDataException("Reserved residual coding.");
        var escape = (1 << parameterBits) - 1;
        var partitionOrder = (int)reader.Read(4);
        var partitions = 1 << partitionOrder;
        var residual = new int[n - order];
        var index = 0;
        for (var part = 0; part < partitions; part++)
        {
            var count = (n >> partitionOrder) - (part == 0 ? order : 0);
            var k = (int)reader.Read(parameterBits);
            if (k == escape)
            {
                var rawBits = (int)reader.Read(5);
                for (var i = 0; i < count; i++)
                {
                    residual[index++] = rawBits == 0 ? 0 : reader.ReadSigned(rawBits);
                }

                continue;
            }

            for (var i = 0; i < count; i++)
            {
                var u = (reader.ReadUnary() << k) | (k > 0 ? (uint)reader.Read(k) : 0u);
                residual[index++] = (int)(u >> 1) ^ -(int)(u & 1);
            }
        }

        return residual;
    }

    private sealed class BitReader(byte[] data, int start)
    {
        private long bit = start * 8L;

        public int BytePosition => (int)(bit / 8);

        public void SeekByte(int position) => bit = position * 8L;

        public void AlignToByte() => bit = (bit + 7) / 8 * 8;

        public ulong Read(int count)
        {
            ulong value = 0;
            for (var i = 0; i < count; i++)
            {
                var index = (int)(bit >> 3);
                if (index >= data.Length)
                {
                    throw new InvalidDataException("FLAC stream ends early.");
                }

                value = (value << 1) | (uint)((data[index] >> (7 - (int)(bit & 7))) & 1);
                bit++;
            }

            return value;
        }

        public int ReadSigned(int count)
        {
            var value = (long)Read(count);
            return (int)(value >= 1L << (count - 1) ? value - (1L << count) : value);
        }

        public uint ReadUnary()
        {
            uint zeros = 0;
            while (Read(1) == 0)
            {
                zeros++;
            }

            return zeros;
        }
    }
}
