namespace Diduny.Win.Core.Realtime;

// Port of: PreConnectAudioBuffer (Diduny/Core/Services/PreConnectAudioBuffer.swift)
/// <summary>
/// Bounded FIFO for audio produced while the realtime socket is connecting or reconnecting. Past the cap the
/// oldest chunks are evicted, so a stalled connection costs the oldest audio, never unbounded memory. The newest
/// chunk is always kept, even when it alone is larger than the cap. Not thread-safe: the caller locks.
/// </summary>
public sealed class PreConnectAudioBuffer(int maxBytes = PreConnectAudioBuffer.DefaultMaxBytes)
{
    /// <summary>About 15 s of 16 kHz mono s16le: covers a connect plus one reconnect backoff.</summary>
    public const int DefaultMaxBytes = 480_000;

    private readonly Queue<byte[]> chunks = new();

    public int MaxBytes { get; } = maxBytes;

    public int TotalBytes { get; private set; }

    public bool DidOverflow { get; private set; }

    public bool IsEmpty => chunks.Count == 0;

    public int Count => chunks.Count;

    /// <summary>All held chunks, joined (Swift <c>data</c>; the no-speech gate scans it).</summary>
    public byte[] Data
    {
        get
        {
            var data = new byte[TotalBytes];
            var offset = 0;
            foreach (var chunk in chunks)
            {
                chunk.CopyTo(data, offset);
                offset += chunk.Length;
            }

            return data;
        }
    }

    public void Append(byte[] data)
    {
        chunks.Enqueue(data);
        TotalBytes += data.Length;
        while (TotalBytes > MaxBytes && chunks.Count > 1)
        {
            TotalBytes -= chunks.Dequeue().Length;
            DidOverflow = true;
        }
    }

    public byte[]? RemoveFirst()
    {
        if (chunks.Count == 0)
        {
            return null;
        }

        var chunk = chunks.Dequeue();
        TotalBytes -= chunk.Length;
        return chunk;
    }

    public void RemoveAll()
    {
        chunks.Clear();
        TotalBytes = 0;
        DidOverflow = false;
    }
}
