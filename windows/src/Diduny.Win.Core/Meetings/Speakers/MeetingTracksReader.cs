using System.Buffers.Binary;
using Diduny.Win.Core.Library;

namespace Diduny.Win.Core.Meetings.Speakers;

/// <summary>The tracks file is not 2-channel. The message is for the log type only; it is never shown.</summary>
public sealed class TracksNotTwoChannelsException() : Exception("The meeting tracks file doesn't have two channels.");

// Port of: MeetingTracksReader (Diduny/Core/Services/MeetingTracksReader.swift), rule A only: the envelope. The mono
// channel files for voice detection (rule B) are not ported (spec 11 section 0.3, Q33).
/// <summary>
/// Reads a meeting's 2-channel file (<see cref="MeetingTracksWriter"/>, kept as <c>.tracks.flac</c> or <c>.tracks.wav</c>)
/// in blocks, so a long meeting is never held in memory: the per-10 ms energy of each channel.
/// </summary>
public static class MeetingTracksReader
{
    // Port of: MeetingTracksReader.Envelope
    /// <summary>Sum of squared samples per 10 ms frame, per channel. Channel 1 = microphone, channel 2 = system.</summary>
    public sealed record Envelope(IReadOnlyList<float> Mic, IReadOnlyList<float> System)
    {
        public const double DefaultFramesPerSecond = 100;

        public double FramesPerSecond { get; init; } = DefaultFramesPerSecond;

        public float MicTotal => Mic.Sum();

        public float SystemTotal => System.Sum();
    }

    /// <summary>
    /// The envelope of <paramref name="path"/>. <paramref name="range"/> limits reading to a trimmed part (seconds from
    /// the start). Throws <see cref="TracksNotTwoChannelsException"/>, <see cref="InvalidDataException"/> or an I/O error.
    /// </summary>
    public static Envelope Read(string path, AudioTrimRange? range)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        var magic = new byte[4];
        stream.ReadExactly(magic);
        stream.Position = 0;
        return magic.AsSpan().SequenceEqual("fLaC"u8) ? ReadFlac(stream, range) : ReadWav(stream, range);
    }

    private static Envelope ReadWav(FileStream stream, AudioTrimRange? range)
    {
        var header = new byte[(int)Math.Min(stream.Length, 64 * 1024)];
        stream.ReadExactly(header);
        var layout = MeetingWav.Parse(header) ?? throw new InvalidDataException("Not a PCM WAV file");
        if (layout.Channels != 2)
        {
            throw new TracksNotTwoChannelsException();
        }

        if (layout.BlockAlign != 4)
        {
            throw new InvalidDataException("Not 16-bit PCM");
        }

        // A file never closed has size fields of 0: read what is there.
        var present = (stream.Length - layout.DataOffset) / layout.BlockAlign;
        var declared = layout.DeclaredDataSize / layout.BlockAlign;
        var length = declared > 0 && declared <= present ? declared : present;
        var (start, end) = Bounds(length, layout.SampleRate, range);
        stream.Position = layout.DataOffset + (start * layout.BlockAlign);

        var builder = new EnvelopeBuilder(layout.SampleRate);
        var block = new byte[builder.SamplesPerFrame * 100 * layout.BlockAlign];
        var position = start;
        while (position < end)
        {
            var toRead = (int)Math.Min(block.Length / layout.BlockAlign, end - position) * layout.BlockAlign;
            var read = stream.ReadAtLeast(block.AsSpan(0, toRead), toRead, throwOnEndOfStream: false);
            var frames = read / layout.BlockAlign;
            if (frames == 0)
            {
                break;
            }

            for (var i = 0; i < frames; i++)
            {
                var mic = BinaryPrimitives.ReadInt16LittleEndian(block.AsSpan(i * 4)) / 32768f;
                var system = BinaryPrimitives.ReadInt16LittleEndian(block.AsSpan((i * 4) + 2)) / 32768f;
                builder.Add(mic, system);
            }

            position += frames;
        }

        return builder.Finish();
    }

    private static Envelope ReadFlac(FileStream stream, AudioTrimRange? range)
    {
        using var reader = new FlacReader(stream);
        if (reader.Channels != 2)
        {
            throw new TracksNotTwoChannelsException();
        }

        var scale = 1f / (1L << (reader.BitsPerSample - 1));
        var length = reader.TotalSamples > 0 ? reader.TotalSamples : long.MaxValue;
        var (start, end) = Bounds(length, reader.SampleRate, range);
        var builder = new EnvelopeBuilder(reader.SampleRate);
        long position = 0;
        while (position < end && reader.ReadFrame() is { } frame)
        {
            var count = frame[0].Length;
            var from = (int)Math.Clamp(start - position, 0, count);
            var to = (int)Math.Clamp(end - position, 0, count);
            for (var i = from; i < to; i++)
            {
                builder.Add(frame[0][i] * scale, frame[1][i] * scale);
            }

            position += count;
        }

        return builder.Finish();
    }

    /// <summary>Mac: <c>min(length, AVAudioFramePosition(seconds * sampleRate))</c>, truncated.</summary>
    private static (long Start, long End) Bounds(long length, int sampleRate, AudioTrimRange? range) =>
        range is null
            ? (0, length)
            : (Math.Min(length, (long)(range.StartSeconds * sampleRate)), Math.Min(length, (long)(range.EndSeconds * sampleRate)));

    /// <summary>Frames of <c>sampleRate / 100</c> samples; the last partial frame is kept (Mac block loop).</summary>
    private sealed class EnvelopeBuilder(int sampleRate)
    {
        private readonly List<float> mic = [];
        private readonly List<float> system = [];
        private float micEnergy;
        private float systemEnergy;
        private int filled;

        public int SamplesPerFrame { get; } = Math.Max(1, (int)(sampleRate / Envelope.DefaultFramesPerSecond));

        public void Add(float micSample, float systemSample)
        {
            micEnergy += micSample * micSample;
            systemEnergy += systemSample * systemSample;
            if (++filled == SamplesPerFrame)
            {
                Flush();
            }
        }

        public Envelope Finish()
        {
            if (filled > 0)
            {
                Flush();
            }

            return new Envelope(mic, system);
        }

        private void Flush()
        {
            mic.Add(micEnergy);
            system.Add(systemEnergy);
            micEnergy = 0;
            systemEnergy = 0;
            filled = 0;
        }
    }
}
