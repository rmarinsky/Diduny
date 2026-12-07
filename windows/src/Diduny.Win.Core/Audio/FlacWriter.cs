using System.Security.Cryptography;

namespace Diduny.Win.Core.Audio;

/// <summary>
/// A FLAC encoder for 16-bit PCM: the Windows side of AudioCompressionService
/// (Diduny/Core/Services/AudioCompressionService.swift), which compresses the dictation WAV to FLAC with AVFoundation
/// on the Mac. Recordings are stored as <c>Recordings\&lt;uuid&gt;.flac</c> and uploaded as <c>recording.flac</c>
/// (spec 07 section 6.1, spec 08 section 2).
/// Fixed-blocksize frames of 4096 samples, independent channels, FIXED predictors of order 0 to 4 (or CONSTANT and
/// VERBATIM subframes when smaller), partitioned Rice residuals with escape codes. STREAMINFO is patched with the
/// sample count and the MD5 of the audio at the end, so the stream must be seekable.
/// </summary>
public sealed class FlacWriter : IDisposable
{
    public const int BlockSize = 4096;
    private const int BitsPerSample = 16;
    private const int MaxPartitionOrder = 6;

    private readonly Stream stream;
    private readonly bool leaveOpen;
    private readonly int channels;
    private readonly int sampleRate;
    private readonly IncrementalHash md5 = IncrementalHash.CreateHash(HashAlgorithmName.MD5);
    private readonly int[][] block;
    private readonly long streamInfoPosition;
    private int blockFill;
    private long totalSamples;
    private long frameNumber;
    private int minFrameBytes = int.MaxValue;
    private int maxFrameBytes;
    private bool disposed;

    public FlacWriter(Stream stream, int sampleRate, int channels, bool leaveOpen = false)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(channels, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(channels, 8);
        if (!stream.CanSeek)
        {
            throw new ArgumentException("FLAC output must be seekable", nameof(stream));
        }

        this.stream = stream;
        this.leaveOpen = leaveOpen;
        this.channels = channels;
        this.sampleRate = sampleRate;
        block = [.. Enumerable.Range(0, channels).Select(_ => new int[BlockSize])];
        stream.Write("fLaC"u8);
        streamInfoPosition = stream.Position;
        WriteStreamInfo();
    }

    /// <summary>
    /// Encodes a 16-bit PCM WAV file (any rate, 1 to 8 channels) to FLAC, streamed in blocks, not loaded into memory
    /// (spec 03 section 3.4). Reads the header's data size, cut to the bytes present.
    /// </summary>
    public static void EncodeWav(string wavPath, string flacPath)
    {
        var temp = flacPath + ".tmp";
        using (var input = new FileStream(wavPath, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            var header = new byte[(int)Math.Min(input.Length, 64 * 1024)];
            input.ReadExactly(header);
            var layout = Meetings.MeetingWav.Parse(header) ?? throw new InvalidDataException("Not a PCM WAV file");
            var remaining = Math.Min(layout.DeclaredDataSize, input.Length - layout.DataOffset) / layout.BlockAlign * layout.BlockAlign;
            input.Position = layout.DataOffset;
            using var file = new FileStream(temp, FileMode.Create, FileAccess.ReadWrite, FileShare.None);
            using (var writer = new FlacWriter(file, layout.SampleRate, layout.Channels, leaveOpen: true))
            {
                var buffer = new byte[BlockSize * layout.BlockAlign * 4];
                while (remaining > 0)
                {
                    var read = input.Read(buffer, 0, (int)Math.Min(buffer.Length, remaining));
                    if (read <= 0)
                    {
                        break;
                    }

                    read -= read % 2;
                    remaining -= read;
                    writer.Write(System.Runtime.InteropServices.MemoryMarshal.Cast<byte, short>(buffer.AsSpan(0, read)));
                }

                writer.Finish();
            }

            file.Flush(flushToDisk: true);
        }

        File.Move(temp, flacPath, overwrite: true);
    }

    /// <summary>The STREAMINFO total sample count (frames per channel); null when the file is not FLAC.</summary>
    public static long? ReadTotalSamples(string flacPath)
    {
        var bytes = new byte[26];
        using (var stream = new FileStream(flacPath, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            if (stream.Read(bytes, 0, bytes.Length) < bytes.Length)
            {
                return null;
            }
        }

        if (!bytes.AsSpan(0, 4).SequenceEqual("fLaC"u8) || (bytes[4] & 0x7F) != 0)
        {
            return null;
        }

        // STREAMINFO: sample rate (20 bits), channels (3), bits per sample (5), total samples (36), from byte 18.
        return (long)(System.Buffers.Binary.BinaryPrimitives.ReadUInt64BigEndian(bytes.AsSpan(18)) & 0xF_FFFF_FFFFUL);
    }

    /// <summary>Adds interleaved samples.</summary>
    public void Write(ReadOnlySpan<short> interleaved)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        md5.AppendData(System.Runtime.InteropServices.MemoryMarshal.AsBytes(interleaved));
        var frames = interleaved.Length / channels;
        for (var i = 0; i < frames; i++)
        {
            for (var c = 0; c < channels; c++)
            {
                block[c][blockFill] = interleaved[(i * channels) + c];
            }

            blockFill++;
            totalSamples++;
            if (blockFill == BlockSize)
            {
                WriteFrame();
            }
        }
    }

    /// <summary>Writes the last partial frame and the final STREAMINFO. Called by Dispose too.</summary>
    public void Finish()
    {
        if (disposed)
        {
            return;
        }

        if (blockFill > 0)
        {
            WriteFrame();
        }

        var end = stream.Position;
        stream.Position = streamInfoPosition;
        WriteStreamInfo();
        stream.Position = end;
        disposed = true;
    }

    public void Dispose()
    {
        Finish();
        md5.Dispose();
        if (!leaveOpen)
        {
            stream.Dispose();
        }
    }

    private void WriteStreamInfo()
    {
        var w = new BitWriter();
        w.Write(1, 1); // last metadata block
        w.Write(0, 7); // STREAMINFO
        w.Write(34, 24);
        var finished = totalSamples > 0 && disposedPending();
        // The last block may be shorter; min and max describe the other blocks (a one-block stream uses its length).
        var blockBytes = (ulong)(totalSamples is > 0 and < BlockSize ? totalSamples : BlockSize);
        w.Write(blockBytes, 16);
        w.Write(blockBytes, 16);
        w.Write((ulong)(finished ? minFrameBytes : 0), 24);
        w.Write((ulong)(finished ? maxFrameBytes : 0), 24);
        w.Write((ulong)sampleRate, 20);
        w.Write((ulong)(channels - 1), 3);
        w.Write(BitsPerSample - 1, 5);
        w.Write((ulong)totalSamples, 36);
        var digest = finished ? md5.GetCurrentHash() : new byte[16];
        foreach (var b in digest)
        {
            w.Write(b, 8);
        }

        stream.Write(w.ToArray());

        bool disposedPending() => blockFill == 0 && frameNumber > 0;
    }

    private void WriteFrame()
    {
        var n = blockFill;
        var w = new BitWriter();
        w.Write(0b11111111111110, 14); // sync
        w.Write(0, 1); // reserved
        w.Write(0, 1); // fixed blocksize
        w.Write(0b0111, 4); // blocksize: 16-bit (n-1) at the end of the header
        w.Write(0b0000, 4); // sample rate from STREAMINFO
        w.Write((ulong)(channels - 1), 4); // independent channels
        w.Write(0b100, 3); // 16 bits per sample
        w.Write(0, 1); // reserved
        WriteUtf8(w, frameNumber);
        w.Write((ulong)(n - 1), 16);
        w.Write(Crc8(w.ToArray()), 8);

        for (var c = 0; c < channels; c++)
        {
            WriteSubframe(w, block[c].AsSpan(0, n));
        }

        w.AlignToByte();
        var bytes = w.ToArray();
        var crc = Crc16(bytes);
        stream.Write(bytes);
        stream.WriteByte((byte)(crc >> 8));
        stream.WriteByte((byte)crc);

        var frameBytes = bytes.Length + 2;
        minFrameBytes = Math.Min(minFrameBytes, frameBytes);
        maxFrameBytes = Math.Max(maxFrameBytes, frameBytes);
        frameNumber++;
        blockFill = 0;
    }

    private static void WriteSubframe(BitWriter w, ReadOnlySpan<int> x)
    {
        var n = x.Length;
        var constant = true;
        for (var i = 1; i < n && constant; i++)
        {
            constant = x[i] == x[0];
        }

        if (constant)
        {
            w.Write(0, 1);
            w.Write(0b000000, 6);
            w.Write(0, 1);
            w.WriteSigned(x[0], BitsPerSample);
            return;
        }

        // Pick the FIXED order whose residual has the smallest sum of magnitudes.
        var bestOrder = 0;
        var bestSum = long.MaxValue;
        var maxOrder = Math.Min(4, n - 1);
        var residuals = new int[5][];
        for (var order = 0; order <= maxOrder; order++)
        {
            var r = Residual(x, order);
            residuals[order] = r;
            long sum = 0;
            foreach (var v in r)
            {
                sum += Math.Abs((long)v);
            }

            if (sum < bestSum)
            {
                bestSum = sum;
                bestOrder = order;
            }
        }

        var coded = new BitWriter();
        coded.Write(0, 1);
        coded.Write((ulong)(0b001000 | bestOrder), 6);
        coded.Write(0, 1);
        for (var i = 0; i < bestOrder; i++)
        {
            coded.WriteSigned(x[i], BitsPerSample);
        }

        WriteResidual(coded, residuals[bestOrder], n, bestOrder);
        var verbatimBits = 8 + ((long)n * BitsPerSample);
        if (coded.BitLength >= verbatimBits)
        {
            w.Write(0, 1);
            w.Write(0b000001, 6);
            w.Write(0, 1);
            foreach (var v in x)
            {
                w.WriteSigned(v, BitsPerSample);
            }

            return;
        }

        w.Append(coded);
    }

    private static int[] Residual(ReadOnlySpan<int> x, int order)
    {
        var r = new int[x.Length - order];
        for (var i = order; i < x.Length; i++)
        {
            r[i - order] = order switch
            {
                0 => x[i],
                1 => x[i] - x[i - 1],
                2 => x[i] - (2 * x[i - 1]) + x[i - 2],
                3 => x[i] - (3 * x[i - 1]) + (3 * x[i - 2]) - x[i - 3],
                _ => x[i] - (4 * x[i - 1]) + (6 * x[i - 2]) - (4 * x[i - 3]) + x[i - 4],
            };
        }

        return r;
    }

    private static void WriteResidual(BitWriter w, int[] residual, int blockSize, int predictorOrder)
    {
        // Try each partition order the block size allows; keep the cheapest.
        var bestOrder = 0;
        var bestBits = long.MaxValue;
        int[]? bestParams = null;
        for (var p = 0; p <= MaxPartitionOrder; p++)
        {
            var partitions = 1 << p;
            if (blockSize % partitions != 0 || (blockSize >> p) <= predictorOrder)
            {
                break;
            }

            var parameters = new int[partitions];
            long bits = 6;
            var start = 0;
            for (var part = 0; part < partitions; part++)
            {
                var count = (blockSize >> p) - (part == 0 ? predictorOrder : 0);
                var (k, cost) = BestRice(residual.AsSpan(start, count));
                parameters[part] = k;
                bits += cost;
                start += count;
            }

            if (bits < bestBits)
            {
                bestBits = bits;
                bestOrder = p;
                bestParams = parameters;
            }
        }

        w.Write(0b00, 2); // Rice, 4-bit parameters
        w.Write((ulong)bestOrder, 4);
        var index = 0;
        for (var part = 0; part < (1 << bestOrder); part++)
        {
            var count = (blockSize >> bestOrder) - (part == 0 ? predictorOrder : 0);
            var k = bestParams![part];
            if (k < 0)
            {
                // Escape: raw signed values of -k bits.
                var rawBits = -k;
                w.Write(0b1111, 4);
                w.Write((ulong)rawBits, 5);
                for (var i = 0; i < count; i++)
                {
                    w.WriteSigned(residual[index++], rawBits);
                }

                continue;
            }

            w.Write((ulong)k, 4);
            for (var i = 0; i < count; i++)
            {
                var v = residual[index++];
                var u = (uint)((v << 1) ^ (v >> 31));
                w.WriteUnary(u >> k);
                if (k > 0)
                {
                    w.Write(u & ((1u << k) - 1), k);
                }
            }
        }
    }

    /// <summary>The cheapest Rice parameter (0..14) for a partition, or a negative raw width for an escape.</summary>
    private static (int K, long Bits) BestRice(ReadOnlySpan<int> values)
    {
        // The best parameter is near log2 of the mean folded value; try the three around it.
        long sumU = 0;
        foreach (var v in values)
        {
            sumU += (uint)((v << 1) ^ (v >> 31));
        }

        var mean = values.Length == 0 ? 0 : sumU / values.Length;
        var k0 = mean <= 1 ? 0 : (int)Math.Floor(Math.Log2(mean));
        var bestK = 0;
        var best = long.MaxValue;
        for (var k = Math.Max(0, k0 - 1); k <= Math.Min(14, k0 + 1); k++)
        {
            long bits = 4;
            foreach (var v in values)
            {
                var u = (uint)((v << 1) ^ (v >> 31));
                bits += 1 + k + (u >> k);
            }

            if (bits < best)
            {
                best = bits;
                bestK = k;
            }
        }

        var maxMagnitude = 0L;
        foreach (var v in values)
        {
            maxMagnitude = Math.Max(maxMagnitude, Math.Abs((long)v));
        }

        var rawBits = 1;
        while ((1L << (rawBits - 1)) <= maxMagnitude && rawBits < 31)
        {
            rawBits++;
        }

        var escape = 4 + 5 + ((long)rawBits * values.Length);
        return escape < best ? (-rawBits, escape) : (bestK, best);
    }

    private static void WriteUtf8(BitWriter w, long value)
    {
        if (value < 0x80)
        {
            w.Write((ulong)value, 8);
            return;
        }

        var bytes = new List<byte>();
        var v = (ulong)value;
        var count = v < 0x800 ? 2 : v < 0x10000 ? 3 : v < 0x200000 ? 4 : v < 0x4000000 ? 5 : v < 0x80000000 ? 6 : 7;
        for (var i = count - 1; i > 0; i--)
        {
            bytes.Insert(0, (byte)(0x80 | (v & 0x3F)));
            v >>= 6;
        }

        var lead = (byte)((0xFF00 >> count) & 0xFF);
        bytes.Insert(0, (byte)(lead | (byte)v));
        foreach (var b in bytes)
        {
            w.Write(b, 8);
        }
    }

    private static byte Crc8(byte[] data)
    {
        byte crc = 0;
        foreach (var b in data)
        {
            crc ^= b;
            for (var i = 0; i < 8; i++)
            {
                crc = (byte)((crc & 0x80) != 0 ? (crc << 1) ^ 0x07 : crc << 1);
            }
        }

        return crc;
    }

    private static ushort Crc16(byte[] data)
    {
        ushort crc = 0;
        foreach (var b in data)
        {
            crc ^= (ushort)(b << 8);
            for (var i = 0; i < 8; i++)
            {
                crc = (ushort)((crc & 0x8000) != 0 ? (crc << 1) ^ 0x8005 : crc << 1);
            }
        }

        return crc;
    }

    /// <summary>MSB-first bit writer.</summary>
    private sealed class BitWriter
    {
        private readonly List<byte> bytes = [];
        private ulong accumulator;
        private int pending;

        public long BitLength => ((long)bytes.Count * 8) + pending;

        public void Write(ulong value, int bits)
        {
            while (bits > 0)
            {
                var take = Math.Min(bits, 8 - pending);
                var part = (value >> (bits - take)) & ((1UL << take) - 1);
                accumulator = (accumulator << take) | part;
                pending += take;
                bits -= take;
                if (pending == 8)
                {
                    bytes.Add((byte)accumulator);
                    accumulator = 0;
                    pending = 0;
                }
            }
        }

        public void Write(uint value, int bits) => Write((ulong)value, bits);

        public void Write(int value, int bits) => Write((ulong)(uint)value, bits);

        public void WriteSigned(int value, int bits) => Write((ulong)value & ((1UL << bits) - 1), bits);

        public void WriteUnary(uint zeros)
        {
            while (zeros >= 32)
            {
                Write(0UL, 32);
                zeros -= 32;
            }

            Write(1UL, (int)zeros + 1);
        }

        public void AlignToByte()
        {
            if (pending > 0)
            {
                Write(0UL, 8 - pending);
            }
        }

        public void Append(BitWriter other)
        {
            foreach (var b in other.bytes)
            {
                Write(b, 8);
            }

            Write(other.accumulator, other.pending);
        }

        public byte[] ToArray()
        {
            if (pending != 0)
            {
                throw new InvalidOperationException("Not byte aligned");
            }

            return [.. bytes];
        }
    }
}
