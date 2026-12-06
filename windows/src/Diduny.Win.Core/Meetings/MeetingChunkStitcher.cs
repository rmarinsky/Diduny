using System.Buffers.Binary;
using Diduny.Win.Core.Logging;

namespace Diduny.Win.Core.Meetings;

// Port of: MeetingChunkStitcher (Diduny/Core/Services/MeetingChunkStitcher.swift)
/// <summary>
/// Joins an ordered list of WAV chunks into one WAV file. The first readable chunk sets the format; later chunks that
/// are empty, unreadable or of another format are skipped and listed in <see cref="Result.SkippedChunks"/>. Streams
/// the PCM bytes; run it off the UI thread.
/// </summary>
public static class MeetingChunkStitcher
{
    /// <param name="TotalFrames">Frames written (Windows addition: the Mac reads it back with AVAudioFile).</param>
    public sealed record Result(string OutputPath, double TotalDurationSeconds, IReadOnlyList<int> SkippedChunks, int AppendedChunkCount, long TotalFrames);

    public enum StitchErrorKind
    {
        NoChunks,
        AllChunksUnreadable,
        WriterSetupFailed,
    }

    public sealed class StitchException : Exception
    {
        public StitchException()
        {
        }

        public StitchException(string message)
            : base(message)
        {
        }

        public StitchException(string message, Exception innerException)
            : base(message, innerException)
        {
        }

        public StitchException(StitchErrorKind kind, Exception? inner = null)
            : base(kind.ToString(), inner)
        {
            Kind = kind;
        }

        public StitchErrorKind Kind { get; }
    }

    /// <summary>A file over 4 GiB cannot be described by a WAV header.</summary>
    public sealed class RepairException : Exception
    {
        public RepairException()
        {
        }

        public RepairException(string message)
            : base(message)
        {
        }

        public RepairException(string message, Exception innerException)
            : base(message, innerException)
        {
        }
    }

    /// <summary>Stitches <paramref name="chunkPaths"/> into <paramref name="outputPath"/> in order. One chunk is copied.
    /// Throws <see cref="StitchException"/> when no chunk is readable.</summary>
    public static Result Stitch(IReadOnlyList<string> chunkPaths, string outputPath)
    {
        if (chunkPaths.Count == 0)
        {
            throw new StitchException(StitchErrorKind.NoChunks);
        }

        TryDelete(outputPath);
        return chunkPaths.Count == 1 ? StitchSingleChunk(chunkPaths[0], outputPath) : StitchMultiple(chunkPaths, outputPath);
    }

    /// <summary>
    /// A process killed mid-write leaves the audio on disk but a header that claims no (or too few) samples. Writes a
    /// corrected copy and returns true; false, writing nothing, when the header needs no repair or the file is not a
    /// WAV. The source never changes. A declared size that fits the file is trusted when the bytes after it are a
    /// RIFF chunk; Windows rule: our writer patches the header every 30 s, so trailing bytes that are not a chunk
    /// header are audio written after the last patch and are kept.
    /// </summary>
    public static bool WriteRepairedCopy(string chunkPath, string outputPath)
    {
        var (fileSize, layout) = MeetingWav.ReadLayout(chunkPath);
        if (layout is null)
        {
            return false;
        }

        var available = fileSize - layout.DataOffset;
        if (available <= 0)
        {
            return false;
        }

        var needsRepair = layout.DeclaredDataSize == 0
            || layout.DeclaredDataSize > available
            || (layout.DeclaredDataSize < available && !HasChunkAfterData(chunkPath, layout, fileSize));
        if (!needsRepair)
        {
            return false;
        }

        if (fileSize > uint.MaxValue)
        {
            throw new RepairException(Path.GetFileName(chunkPath) + " is too large to repair as a WAV file.");
        }

        var audioBytes = available / layout.BlockAlign * layout.BlockAlign;
        TryDelete(outputPath);
        File.Copy(chunkPath, outputPath);
        using var stream = new FileStream(outputPath, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        stream.SetLength(layout.DataOffset + audioBytes);
        Span<byte> value = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32LittleEndian(value, (uint)(layout.DataOffset + audioBytes - 8));
        stream.Position = 4;
        stream.Write(value);
        BinaryPrimitives.WriteUInt32LittleEndian(value, (uint)audioBytes);
        stream.Position = layout.DataOffset - 4;
        stream.Write(value);
        return true;
    }

    /// <summary>True only when the file provably holds no audio bytes: an empty file, or a WAV header with nothing
    /// after it (a chunk opened by a rotation just before the process died).</summary>
    public static bool HasNoAudio(string chunkPath)
    {
        var (fileSize, layout) = MeetingWav.ReadLayout(chunkPath);
        if (fileSize == 0)
        {
            return true;
        }

        return layout is not null && fileSize <= layout.DataOffset;
    }

    private static bool HasChunkAfterData(string path, WavLayout layout, long fileSize)
    {
        var next = layout.DataOffset + layout.DeclaredDataSize + (layout.DeclaredDataSize % 2);
        if (next + 8 > fileSize)
        {
            return false;
        }

        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        stream.Position = next;
        Span<byte> header = stackalloc byte[8];
        stream.ReadExactly(header);
        var id = header[..4];
        foreach (var b in id)
        {
            if (b is < 0x20 or > 0x7E)
            {
                return false;
            }
        }

        return next + 8 + BinaryPrimitives.ReadUInt32LittleEndian(header[4..]) <= fileSize;
    }

    private static Result StitchSingleChunk(string chunkPath, string outputPath)
    {
        var input = Open(chunkPath);
        if (input is not { Frames: > 0 } || input.Layout.SampleRate <= 0)
        {
            Log.Audio.Warning($"[Stitch] single chunk empty or invalid");
            throw new StitchException(StitchErrorKind.AllChunksUnreadable);
        }

        File.Copy(chunkPath, outputPath);
        return new Result(outputPath, (double)input.Frames / input.Layout.SampleRate, [], 1, input.Frames);
    }

    private static Result StitchMultiple(IReadOnlyList<string> chunkPaths, string outputPath)
    {
        var skipped = new List<int>();
        var firstIndex = -1;
        ChunkInput? first = null;
        for (var i = 0; i < chunkPaths.Count; i++)
        {
            if (Open(chunkPaths[i]) is { Frames: > 0 } readable)
            {
                first = readable;
                firstIndex = i;
                break;
            }

            skipped.Add(i + 1);
            Log.Audio.Warning($"[Stitch] chunk {i + 1} unreadable or empty");
        }

        if (first is null)
        {
            throw new StitchException(StitchErrorKind.AllChunksUnreadable);
        }

        FileStream output;
        try
        {
            output = new FileStream(outputPath, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new StitchException(StitchErrorKind.WriterSetupFailed, ex);
        }

        long totalBytes = 0;
        var appended = 0;
        using (output)
        {
            output.Write(MeetingWav.Header(0, first.Layout.Channels, first.Layout.SampleRate));
            for (var i = firstIndex; i < chunkPaths.Count; i++)
            {
                var chunk = i == firstIndex ? first : Open(chunkPaths[i]);
                if (chunk is not { Frames: > 0 })
                {
                    skipped.Add(i + 1);
                    Log.Audio.Warning($"[Stitch] chunk {i + 1} is empty or unreadable");
                    continue;
                }

                if (chunk.Layout.SampleRate != first.Layout.SampleRate || chunk.Layout.Channels != first.Layout.Channels)
                {
                    skipped.Add(i + 1);
                    Log.Audio.Warning($"[Stitch] chunk {i + 1} format mismatch");
                    continue;
                }

                try
                {
                    totalBytes += CopyData(chunkPaths[i], chunk, output);
                    appended += 1;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    skipped.Add(i + 1);
                    Log.Audio.Warning($"[Stitch] chunk {i + 1} failed: {Log.Error(ex)}");
                }
            }

            output.Position = 0;
            output.Write(MeetingWav.Header(totalBytes, first.Layout.Channels, first.Layout.SampleRate));
            output.Flush(flushToDisk: true);
        }

        var frames = totalBytes / first.Layout.BlockAlign;
        var duration = (double)frames / first.Layout.SampleRate;
        skipped.Sort();
        Log.Audio.Info($"[Stitch] wrote {appended}/{chunkPaths.Count} chunks ({duration:0.0}s) skipped={skipped.Count}");
        return new Result(outputPath, duration, skipped, appended, frames);
    }

    private static long CopyData(string path, ChunkInput chunk, FileStream output)
    {
        var bytes = chunk.Frames * chunk.Layout.BlockAlign;
        using var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        input.Position = chunk.Layout.DataOffset;
        var buffer = new byte[64 * 1024];
        var remaining = bytes;
        while (remaining > 0)
        {
            var read = input.Read(buffer, 0, (int)Math.Min(buffer.Length, remaining));
            if (read <= 0)
            {
                throw new IOException("Chunk ended early");
            }

            output.Write(buffer, 0, read);
            remaining -= read;
        }

        return bytes;
    }

    private static ChunkInput? Open(string path)
    {
        try
        {
            if (!File.Exists(path))
            {
                return null;
            }

            var (fileSize, layout) = MeetingWav.ReadLayout(path);
            if (layout is null || layout.SampleRate <= 0 || layout.Channels <= 0)
            {
                return null;
            }

            var frames = Math.Min(layout.DeclaredDataSize, Math.Max(0, fileSize - layout.DataOffset)) / layout.BlockAlign;
            return new ChunkInput(layout, frames);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    private sealed record ChunkInput(WavLayout Layout, long Frames);
}
