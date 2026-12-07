using System.Buffers.Binary;

namespace Diduny.Win.Core.Meetings.Engine;

// Port of: MeetingAudioFanOut (Diduny/Core/Services/MeetingAudioFanOut.swift)
/// <summary>
/// The one live-audio callback of a meeting (ADR-0013 D1). Capture calls <see cref="Deliver"/>; a switch only swaps
/// the consumer, so it never touches capture or the saved file and no buffer goes to two engines.
/// </summary>
public sealed class MeetingAudioFanOut
{
    private readonly Lock gate = new();
    private Action<byte[]>? consumer;
    private int frames;
    private int levelBits;

    /// <summary>The latest mixed mic + system level, 0...1 on the dictation meter's -60...0 dB scale. Set on every
    /// delivery, with or without a consumer, so Record only and a switch in progress still move the meter.</summary>
    public float Level => BitConverter.Int32BitsToSingle(Volatile.Read(ref levelBits));

    /// <summary>16-bit mono frames delivered so far. Counted in the same lock section that picks the consumer, so a cut
    /// read in <see cref="SetConsumer"/> splits the stream exactly where the consumers changed.</summary>
    public int DeliveredFrames
    {
        get
        {
            lock (gate)
            {
                return frames;
            }
        }
    }

    /// <summary>16 kHz mono s16le from the capture (writer) thread.</summary>
    public void Deliver(byte[] data)
    {
        ArgumentNullException.ThrowIfNull(data);
        Action<byte[]>? current;
        lock (gate)
        {
            current = consumer;
            frames += data.Length / 2;
        }

        Volatile.Write(ref levelBits, BitConverter.SingleToInt32Bits(LevelOf(data)));
        current?.Invoke(data);
    }

    /// <summary>RMS of 16-bit mono PCM mapped like the dictation meter: -60 dB is 0, 0 dB is 1.</summary>
    public static float LevelOf(ReadOnlySpan<byte> pcm16)
    {
        var count = pcm16.Length / 2;
        if (count == 0)
        {
            return 0;
        }

        var sum = 0f;
        for (var i = 0; i < count; i++)
        {
            var value = BinaryPrimitives.ReadInt16LittleEndian(pcm16[(i * 2)..]) / (float)short.MaxValue;
            sum += value * value;
        }

        var db = 20 * MathF.Log10(MathF.Max(MathF.Sqrt(sum / count), 0.0001f));
        return Math.Clamp((db + 60) / 60, 0, 1);
    }

    /// <summary>Pushes <see cref="Level"/> to <paramref name="sink"/> about 20 times a second until
    /// <paramref name="cancellationToken"/> is cancelled, then pushes 0 once.</summary>
    /// <param name="delay">The wait between pushes (tests pass their own).</param>
    public static async Task RunLevelPumpAsync(
        MeetingAudioFanOut fanOut,
        TimeSpan interval,
        Action<float> sink,
        Func<TimeSpan, CancellationToken, Task> delay,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(fanOut);
        ArgumentNullException.ThrowIfNull(sink);
        ArgumentNullException.ThrowIfNull(delay);
        try
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                sink(fanOut.Level);
                await delay(interval, cancellationToken).ConfigureAwait(true);
            }
        }
        catch (OperationCanceledException)
        {
        }

        sink(0);
    }

    /// <summary>Swaps the consumer and reads the frame offset in one lock section: that offset is the cut.
    /// <paramref name="readFrame"/> null reads <see cref="DeliveredFrames"/>.</summary>
    public int SetConsumer(Action<byte[]>? next, Func<int>? readFrame = null)
    {
        lock (gate)
        {
            consumer = next;
            return readFrame?.Invoke() ?? frames;
        }
    }
}
