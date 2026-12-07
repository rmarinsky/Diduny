namespace Diduny.Win.Core.Meetings.Speakers;

/// <summary>
/// A streaming FLAC decoder, the read side of <see cref="Audio.FlacWriter"/>: the Mac reads the meeting's
/// <c>tracks.flac</c> with AVAudioFile; Windows has no system FLAC reader in plain .NET. Decodes CONSTANT, VERBATIM,
/// FIXED and LPC subframes, Rice and Rice2 residuals with escapes, wasted bits and the three stereo decorrelations.
/// Frame CRCs are not checked. One frame is decoded at a time, so a long meeting is never held in memory.
/// </summary>
public sealed class FlacReader : IDisposable
{
    private readonly BitReader bits;
    private readonly int streamBitsPerSample;

    public FlacReader(Stream stream)
    {
        bits = new BitReader(stream);
        if (bits.ReadBits(32) != 0x664C6143) // "fLaC"
        {
            throw new InvalidDataException("Not a FLAC stream");
        }

        var last = false;
        var sawStreamInfo = false;
        while (!last)
        {
            last = bits.ReadBits(1) == 1;
            var type = (int)bits.ReadBits(7);
            var length = (int)bits.ReadBits(24);
            if (type == 0)
            {
                bits.ReadBits(16); // min block size
                bits.ReadBits(16); // max block size
                bits.ReadBits(24); // min frame size
                bits.ReadBits(24); // max frame size
                SampleRate = (int)bits.ReadBits(20);
                Channels = (int)bits.ReadBits(3) + 1;
                streamBitsPerSample = (int)bits.ReadBits(5) + 1;
                TotalSamples = ((long)bits.ReadBits(4) << 32) | bits.ReadBits(32);
                bits.Skip(16); // MD5
                bits.Skip(length - 34);
                sawStreamInfo = true;
            }
            else
            {
                bits.Skip(length);
            }
        }

        if (!sawStreamInfo)
        {
            throw new InvalidDataException("FLAC stream without STREAMINFO");
        }

        BitsPerSample = streamBitsPerSample;
    }

    public int SampleRate { get; }

    public int Channels { get; }

    public int BitsPerSample { get; }

    /// <summary>Frames per channel from STREAMINFO; 0 when the encoder did not know it.</summary>
    public long TotalSamples { get; }

    /// <summary>The next frame, one array per channel, as signed integers of <see cref="BitsPerSample"/> bits; null at the end.</summary>
    public int[][]? ReadFrame()
    {
        if (!bits.SeekSync())
        {
            return null;
        }

        // Sync (14 bits) read by SeekSync; then reserved (1) and blocking strategy (1).
        bits.ReadBits(2);
        var blockSizeCode = (int)bits.ReadBits(4);
        var sampleRateCode = (int)bits.ReadBits(4);
        var channelAssignment = (int)bits.ReadBits(4);
        var sampleSizeCode = (int)bits.ReadBits(3);
        bits.ReadBits(1);
        ReadUtf8Number();

        var blockSize = blockSizeCode switch
        {
            1 => 192,
            >= 2 and <= 5 => 576 << (blockSizeCode - 2),
            6 => (int)bits.ReadBits(8) + 1,
            7 => (int)bits.ReadBits(16) + 1,
            >= 8 => 256 << (blockSizeCode - 8),
            _ => throw new InvalidDataException("Reserved FLAC block size"),
        };

        switch (sampleRateCode)
        {
            case 12:
                bits.ReadBits(8);
                break;
            case 13:
            case 14:
                bits.ReadBits(16);
                break;
        }

        var bitsPerSample = sampleSizeCode switch
        {
            0 => streamBitsPerSample,
            1 => 8,
            2 => 12,
            4 => 16,
            5 => 20,
            6 => 24,
            7 => 32,
            _ => throw new InvalidDataException("Reserved FLAC sample size"),
        };
        bits.ReadBits(8); // CRC-8

        var channels = channelAssignment < 8 ? channelAssignment + 1 : 2;
        if (channelAssignment > 10)
        {
            throw new InvalidDataException("Reserved FLAC channel assignment");
        }

        var output = new int[channels][];
        for (var c = 0; c < channels; c++)
        {
            // The side channel carries one more bit.
            var side = (channelAssignment == 8 && c == 1) || (channelAssignment == 9 && c == 0) || (channelAssignment == 10 && c == 1);
            output[c] = ReadSubframe(blockSize, bitsPerSample + (side ? 1 : 0));
        }

        bits.AlignToByte();
        bits.ReadBits(16); // CRC-16

        Decorrelate(channelAssignment, output, blockSize);
        return output;
    }

    public void Dispose() => bits.Dispose();

    private static void Decorrelate(int assignment, int[][] channels, int n)
    {
        switch (assignment)
        {
            case 8: // left, side
                for (var i = 0; i < n; i++)
                {
                    channels[1][i] = channels[0][i] - channels[1][i];
                }

                break;
            case 9: // side, right
                for (var i = 0; i < n; i++)
                {
                    channels[0][i] += channels[1][i];
                }

                break;
            case 10: // mid, side
                for (var i = 0; i < n; i++)
                {
                    long side = channels[1][i];
                    var mid = ((long)channels[0][i] << 1) | (side & 1);
                    channels[0][i] = (int)((mid + side) >> 1);
                    channels[1][i] = (int)((mid - side) >> 1);
                }

                break;
        }
    }

    private void ReadUtf8Number()
    {
        var first = bits.ReadBits(8);
        var extra = 0;
        while (extra < 7 && (first & (0x80u >> extra)) != 0)
        {
            extra++;
        }

        for (var i = 1; i < extra; i++)
        {
            bits.ReadBits(8);
        }
    }

    private int[] ReadSubframe(int n, int bitsPerSample)
    {
        bits.ReadBits(1); // zero padding
        var type = (int)bits.ReadBits(6);
        var wasted = 0;
        if (bits.ReadBits(1) == 1)
        {
            wasted = 1;
            while (bits.ReadBits(1) == 0)
            {
                wasted++;
            }
        }

        var width = bitsPerSample - wasted;
        var x = new int[n];
        if (type == 0)
        {
            var value = bits.ReadSigned(width);
            Array.Fill(x, value);
        }
        else if (type == 1)
        {
            for (var i = 0; i < n; i++)
            {
                x[i] = bits.ReadSigned(width);
            }
        }
        else if (type is >= 8 and <= 12)
        {
            var order = type & 7;
            for (var i = 0; i < order; i++)
            {
                x[i] = bits.ReadSigned(width);
            }

            ReadResidual(x, n, order);
            RestoreFixed(x, n, order);
        }
        else if (type >= 32)
        {
            var order = (type & 31) + 1;
            for (var i = 0; i < order; i++)
            {
                x[i] = bits.ReadSigned(width);
            }

            var precision = (int)bits.ReadBits(4) + 1;
            var shift = bits.ReadSigned(5);
            var coefficients = new int[order];
            for (var i = 0; i < order; i++)
            {
                coefficients[i] = bits.ReadSigned(precision);
            }

            ReadResidual(x, n, order);
            for (var i = order; i < n; i++)
            {
                long sum = 0;
                for (var j = 0; j < order; j++)
                {
                    sum += (long)coefficients[j] * x[i - 1 - j];
                }

                x[i] += (int)(sum >> shift);
            }
        }
        else
        {
            throw new InvalidDataException("Reserved FLAC subframe type");
        }

        if (wasted > 0)
        {
            for (var i = 0; i < n; i++)
            {
                x[i] <<= wasted;
            }
        }

        return x;
    }

    private static void RestoreFixed(int[] x, int n, int order)
    {
        for (var i = order; i < n; i++)
        {
            x[i] += order switch
            {
                0 => 0,
                1 => x[i - 1],
                2 => (2 * x[i - 1]) - x[i - 2],
                3 => (3 * x[i - 1]) - (3 * x[i - 2]) + x[i - 3],
                _ => (4 * x[i - 1]) - (6 * x[i - 2]) + (4 * x[i - 3]) - x[i - 4],
            };
        }
    }

    /// <summary>Reads the residual into <c>x[order..n]</c>.</summary>
    private void ReadResidual(int[] x, int n, int order)
    {
        var method = (int)bits.ReadBits(2);
        if (method > 1)
        {
            throw new InvalidDataException("Reserved FLAC residual coding");
        }

        var parameterBits = method == 0 ? 4 : 5;
        var escape = method == 0 ? 15u : 31u;
        var partitionOrder = (int)bits.ReadBits(4);
        var partitions = 1 << partitionOrder;
        var index = order;
        for (var p = 0; p < partitions; p++)
        {
            var count = (n >> partitionOrder) - (p == 0 ? order : 0);
            var k = bits.ReadBits(parameterBits);
            if (k == escape)
            {
                var raw = (int)bits.ReadBits(5);
                for (var i = 0; i < count; i++)
                {
                    x[index++] = raw == 0 ? 0 : bits.ReadSigned(raw);
                }

                continue;
            }

            for (var i = 0; i < count; i++)
            {
                var q = bits.ReadUnary();
                var u = (q << (int)k) | (k == 0 ? 0 : bits.ReadBits((int)k));
                x[index++] = (int)(u >> 1) ^ -(int)(u & 1);
            }
        }
    }

    /// <summary>MSB-first bit reader over a buffered stream.</summary>
    private sealed class BitReader(Stream stream) : IDisposable
    {
        private readonly byte[] buffer = new byte[64 * 1024];
        private int length;
        private int position;
        private uint current;
        private int available;

        public uint ReadBits(int count)
        {
            uint value = 0;
            while (count > 0)
            {
                if (available == 0)
                {
                    current = NextByte() ?? throw new EndOfStreamException();
                    available = 8;
                }

                var take = Math.Min(count, available);
                var part = (current >> (available - take)) & ((1u << take) - 1);
                value = take == 32 ? part : (value << take) | part;
                available -= take;
                count -= take;
            }

            return value;
        }

        public int ReadSigned(int count)
        {
            if (count == 0)
            {
                return 0;
            }

            var value = ReadBits(count);
            var shift = 32 - count;
            return (int)(value << shift) >> shift;
        }

        public uint ReadUnary()
        {
            uint zeros = 0;
            while (ReadBits(1) == 0)
            {
                zeros++;
            }

            return zeros;
        }

        public void AlignToByte() => available = 0;

        /// <summary>Skips whole bytes; call only when aligned.</summary>
        public void Skip(int bytes)
        {
            for (var i = 0; i < bytes; i++)
            {
                ReadBits(8);
            }
        }

        /// <summary>Moves to the next frame sync code (0xFFF8 or 0xFFF9) and consumes its first 14 bits. False at the end.</summary>
        public bool SeekSync()
        {
            AlignToByte();
            int? previous = null;
            while (NextByte() is { } b)
            {
                if (previous == 0xFF && (b & 0xFC) == 0xF8)
                {
                    // 14 sync bits read; 2 remain of this byte.
                    current = b;
                    available = 2;
                    return true;
                }

                previous = b;
            }

            return false;
        }

        public void Dispose() => stream.Dispose();

        private byte? NextByte()
        {
            if (position == length)
            {
                length = stream.Read(buffer, 0, buffer.Length);
                position = 0;
                if (length <= 0)
                {
                    length = 0;
                    return null;
                }
            }

            return buffer[position++];
        }
    }
}
