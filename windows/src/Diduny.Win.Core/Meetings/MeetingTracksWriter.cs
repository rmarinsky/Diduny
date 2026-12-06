namespace Diduny.Win.Core.Meetings;

// Port of: MeetingTracksWriter (Diduny/Core/Services/MeetingTracksWriter.swift)
/// <summary>
/// The meeting's 2-channel file next to the mixed mono chunks: 16 kHz, 16-bit, channel 1 = microphone, channel 2 =
/// system audio. Frames line up 1:1 with the mixed file. Plain WAV written by appending: the sizes are patched on
/// <see cref="Close"/> (and every 30 s by the chunk writer); <see cref="RepairHeader"/> fixes them after a crash.
/// Not thread-safe: use from the writer queue.
/// </summary>
public sealed class MeetingTracksWriter : IDisposable
{
    public const int SampleRate = MeetingWav.SampleRate;
    public const int ChannelCount = 2;
    public const int HeaderSize = MeetingWav.HeaderSize;

    private readonly Pcm16WavFile file;

    public MeetingTracksWriter(string path)
    {
        file = new Pcm16WavFile(path, ChannelCount);
    }

    public string FilePath => file.Path;

    public long Frames => file.Frames;

    /// <summary>Appends <c>max(mic.Length, system.Length)</c> frames; a missing or shorter side is silence.</summary>
    public void Append(ReadOnlySpan<float> mic, ReadOnlySpan<float> system)
    {
        var frameCount = Math.Max(mic.Length, system.Length);
        if (frameCount == 0)
        {
            return;
        }

        var data = new short[frameCount * ChannelCount];
        for (var i = 0; i < frameCount; i++)
        {
            data[i * 2] = MeetingWav.ToInt16(i < mic.Length ? mic[i] : 0);
            data[(i * 2) + 1] = MeetingWav.ToInt16(i < system.Length ? system[i] : 0);
        }

        file.Append(data);
    }

    /// <summary>Header sizes + <c>FlushFileBuffers</c> (Windows: every 30 s).</summary>
    public void PatchHeader() => file.PatchHeader();

    public void Close() => file.Close();

    public void Dispose() => Close();

    /// <summary>Sets the RIFF and data sizes from the file length. Safe to call on a closed file.</summary>
    public static bool RepairHeader(string path)
    {
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.Read);
            if (stream.Length < HeaderSize)
            {
                return false;
            }

            const int frameBytes = ChannelCount * 2;
            var dataByteCount = (stream.Length - HeaderSize) / frameBytes * frameBytes;
            stream.Write(Header(dataByteCount));
            stream.SetLength(HeaderSize + dataByteCount);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    public static byte[] Header(long dataByteCount) => MeetingWav.Header(dataByteCount, ChannelCount);
}
