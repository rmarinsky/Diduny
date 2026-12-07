namespace Diduny.Win.Core.Engines.Switch;

// Port of: MeetingAudioFanOut (Diduny/Core/Services/MeetingAudioFanOut.swift). The level pump is P6 (meetings).
/// <summary>The one live-audio callback of a recording (ADR-0013 D1). Capture calls <see cref="Deliver"/>; a switch only
/// swaps the consumer, so it never touches capture or the saved file and no buffer goes to two engines.</summary>
public sealed class EngineAudioFanOut
{
    private readonly Lock gate = new();
    private Action<byte[]>? consumer;
    private int frames;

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

    /// <summary>Called on the capture thread.</summary>
    public void Deliver(byte[] data)
    {
        ArgumentNullException.ThrowIfNull(data);
        Action<byte[]>? current;
        lock (gate)
        {
            current = consumer;
            frames += data.Length / 2;
        }

        current?.Invoke(data);
    }

    /// <summary>Swaps the consumer and reads the frame offset in one lock section: that offset is the cut.</summary>
    public int SetConsumer(Action<byte[]>? next)
    {
        lock (gate)
        {
            consumer = next;
            return frames;
        }
    }
}
