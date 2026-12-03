namespace Diduny.Win.Core.Audio;

/// <summary>
/// Groups the small WASAPI buffers (about 10 ms each) into the 100 ms s16le chunks of spec 01 section 3.3
/// (<c>IMicrophoneSource.AudioChunk</c>), and the meter level into one value per <see cref="LevelSamples"/>
/// (the loudest buffer of that window), so the UI thread gets 20 updates a second, not 100. Not thread-safe: one
/// producer (the capture thread), then <see cref="Flush"/> after the capture thread ended.
/// </summary>
public sealed class Pcm16Chunker
{
    /// <summary>100 ms at 16 kHz.</summary>
    public const int ChunkSamples = 1600;

    /// <summary>50 ms at 16 kHz.</summary>
    public const int LevelSamples = 800;

    private readonly short[] pending = new short[ChunkSamples];
    private int pendingCount;
    private int levelCount;
    private float levelMax;

    /// <summary>Adds converted samples. Calls <paramref name="chunk"/> for each full 100 ms chunk and
    /// <paramref name="level"/> once per 50 ms window.</summary>
    public void Add(ReadOnlySpan<short> samples, Action<byte[]> chunk, Action<float>? level = null)
    {
        if (samples.IsEmpty)
        {
            return;
        }

        if (level is not null)
        {
            levelMax = Math.Max(levelMax, AudioLevel.OfPcm16(samples));
            levelCount += samples.Length;
            if (levelCount >= LevelSamples)
            {
                level(levelMax);
                levelCount = 0;
                levelMax = 0;
            }
        }

        while (!samples.IsEmpty)
        {
            var take = Math.Min(ChunkSamples - pendingCount, samples.Length);
            samples[..take].CopyTo(pending.AsSpan(pendingCount));
            pendingCount += take;
            samples = samples[take..];
            if (pendingCount == ChunkSamples)
            {
                chunk(ToBytes(pending.AsSpan(0, pendingCount)));
                pendingCount = 0;
            }
        }
    }

    /// <summary>The part chunk that was filling (the tail at Stop); null when empty.</summary>
    public byte[]? Flush()
    {
        if (pendingCount == 0)
        {
            return null;
        }

        var bytes = ToBytes(pending.AsSpan(0, pendingCount));
        pendingCount = 0;
        levelCount = 0;
        levelMax = 0;
        return bytes;
    }

    private static byte[] ToBytes(ReadOnlySpan<short> samples)
    {
        var bytes = new byte[samples.Length * 2];
        System.Runtime.InteropServices.MemoryMarshal.AsBytes(samples).CopyTo(bytes);
        return bytes;
    }
}
