using System.Buffers.Binary;
using System.Runtime.InteropServices;
using Diduny.Win.Core.Audio;

namespace Diduny.Win.Core.Meetings;

/// <summary>Where the audio of a RIFF/WAVE file starts, what its header claims, and its format.</summary>
internal sealed record WavLayout(long DataOffset, long DeclaredDataSize, int BlockAlign, int Channels, int SampleRate);

/// <summary>Reads WAV and FLAC facts from disk without loading the audio.</summary>
internal static class MeetingWav
{
    public const int SampleRate = 16000;
    public const int HeaderSize = 44;

    /// <summary>The file size and the layout of the first 64 KB; layout null when it is not a WAV with fmt and data.</summary>
    public static (long FileSize, WavLayout? Layout) ReadLayout(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        var header = new byte[(int)Math.Min(stream.Length, 64 * 1024)];
        stream.ReadExactly(header);
        return (stream.Length, Parse(header));
    }

    public static WavLayout? Parse(ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length < 12 || !bytes[..4].SequenceEqual("RIFF"u8) || !bytes[8..12].SequenceEqual("WAVE"u8))
        {
            return null;
        }

        var offset = 12;
        int? blockAlign = null;
        int channels = 0, sampleRate = 0;
        while (offset + 8 <= bytes.Length)
        {
            long size = BinaryPrimitives.ReadUInt32LittleEndian(bytes[(offset + 4)..]);
            var id = bytes.Slice(offset, 4);
            if (id.SequenceEqual("fmt "u8) && offset + 24 <= bytes.Length)
            {
                channels = BinaryPrimitives.ReadUInt16LittleEndian(bytes[(offset + 10)..]);
                sampleRate = BinaryPrimitives.ReadInt32LittleEndian(bytes[(offset + 12)..]);
                blockAlign = BinaryPrimitives.ReadUInt16LittleEndian(bytes[(offset + 20)..]);
            }
            else if (id.SequenceEqual("data"u8))
            {
                return blockAlign is > 0 ? new WavLayout(offset + 8, size, blockAlign.Value, channels, sampleRate) : null;
            }

            var next = offset + 8 + size + (size % 2);
            if (next > int.MaxValue)
            {
                return null;
            }

            offset = (int)next;
        }

        return null;
    }

    /// <summary>
    /// Frames a reader sees (Swift <c>AVAudioFile.length</c>): the declared data size, cut to the bytes present; null
    /// when the file is not a readable WAV or FLAC. A FLAC file gives its STREAMINFO sample count.
    /// </summary>
    public static long? FrameCount(string path)
    {
        try
        {
            if (!File.Exists(path))
            {
                return null;
            }

            if (Path.GetExtension(path).Equals(".flac", StringComparison.OrdinalIgnoreCase))
            {
                return FlacWriter.ReadTotalSamples(path);
            }

            var (fileSize, layout) = ReadLayout(path);
            if (layout is null || layout.SampleRate <= 0)
            {
                return null;
            }

            var available = Math.Max(0, fileSize - layout.DataOffset);
            return Math.Min(layout.DeclaredDataSize, available) / layout.BlockAlign;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>A plain 44-byte PCM 16-bit header.</summary>
    public static byte[] Header(long dataByteCount, int channels, int sampleRate = SampleRate)
    {
        var blockAlign = channels * 2;
        var header = new byte[HeaderSize];
        var span = header.AsSpan();
        "RIFF"u8.CopyTo(span);
        BinaryPrimitives.WriteUInt32LittleEndian(span[4..], (uint)(36 + dataByteCount));
        "WAVE"u8.CopyTo(span[8..]);
        "fmt "u8.CopyTo(span[12..]);
        BinaryPrimitives.WriteUInt32LittleEndian(span[16..], 16);
        BinaryPrimitives.WriteUInt16LittleEndian(span[20..], 1);
        BinaryPrimitives.WriteUInt16LittleEndian(span[22..], (ushort)channels);
        BinaryPrimitives.WriteUInt32LittleEndian(span[24..], (uint)sampleRate);
        BinaryPrimitives.WriteUInt32LittleEndian(span[28..], (uint)(sampleRate * blockAlign));
        BinaryPrimitives.WriteUInt16LittleEndian(span[32..], (ushort)blockAlign);
        BinaryPrimitives.WriteUInt16LittleEndian(span[34..], 16);
        "data"u8.CopyTo(span[36..]);
        BinaryPrimitives.WriteUInt32LittleEndian(span[40..], (uint)dataByteCount);
        return header;
    }

    public static short ToInt16(float sample) => (short)(Math.Clamp(sample, -1f, 1f) * short.MaxValue);
}

/// <summary>
/// A 16 kHz 16-bit PCM WAV written by appending. <see cref="PatchHeader"/> writes the sizes and flushes to disk; the
/// chunk writer calls it every 30 s (spec 03 section 3.4), so a killed process leaves a nearly correct header.
/// Not thread-safe: one writer queue.
/// </summary>
internal sealed class Pcm16WavFile : IDisposable
{
    private readonly FileStream stream;
    private readonly int channels;
    private bool closed;

    public Pcm16WavFile(string path, int channels)
    {
        this.channels = channels;
        Path = path;
        stream = new FileStream(path, FileMode.Create, FileAccess.ReadWrite, FileShare.Read | FileShare.Delete);
        stream.Write(MeetingWav.Header(0, channels));
    }

    public string Path { get; }

    public long DataBytes { get; private set; }

    public long Frames => DataBytes / (channels * 2);

    public void Append(ReadOnlySpan<short> interleaved)
    {
        var bytes = MemoryMarshal.AsBytes(interleaved);
        stream.Write(bytes);
        DataBytes += bytes.Length;
    }

    /// <summary>Writes the RIFF and data sizes, then <c>FlushFileBuffers</c>.</summary>
    public void PatchHeader()
    {
        var end = stream.Position;
        stream.Position = 0;
        stream.Write(MeetingWav.Header(DataBytes, channels));
        stream.Position = end;
        stream.Flush(flushToDisk: true);
    }

    /// <summary>Patches the header and closes. Safe to call twice.</summary>
    public void Close()
    {
        if (closed)
        {
            return;
        }

        closed = true;
        try
        {
            PatchHeader();
        }
        finally
        {
            stream.Dispose();
        }
    }

    public void Dispose() => Close();
}
