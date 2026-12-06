namespace Diduny.Win.Native.Audio;

/// <summary>What to do with one loopback packet: zeros to insert before it, frames to drop from its start.</summary>
internal readonly record struct PacketPlacement(long FillFrames, long SkipFrames);

/// <summary>
/// The wall-clock timeline of the loopback stream (spec 03 section 3.2). WASAPI loopback sends no packets while
/// nothing plays, so the output must be advanced with zeros. Each packet's QPC position (100 ns units) says where it
/// belongs on the timeline; the clock counts what was written (in 100 ns, so a format change on reopen keeps the
/// count) and says how many zeros to insert or how many frames to drop. Pure, so it can be tested.
/// </summary>
internal sealed class LoopbackClock
{
    public const long TicksPerSecond = 10_000_000;

    /// <summary>A gap longer than this between packets is a clock error, not silence (the wall-clock fill covers real silence).</summary>
    public const long MaxGapTicks = 10 * TicksPerSecond;

    private readonly long startTicks;
    private readonly long toleranceTicks;
    private double writtenTicks;

    /// <param name="startTicks">The stream start in QPC 100 ns units.</param>
    /// <param name="toleranceTicks">Timestamp jitter below this is ignored: no zeros, no drop.</param>
    public LoopbackClock(long startTicks, long toleranceTicks)
    {
        this.startTicks = startTicks;
        this.toleranceTicks = toleranceTicks;
    }

    public long ClockAnomalies { get; private set; }

    public double WrittenSeconds => writtenTicks / TicksPerSecond;

    /// <summary>Places a packet of <paramref name="frames"/> frames that starts at <paramref name="packetTicks"/>.</summary>
    public PacketPlacement Place(long packetTicks, long frames, int rate)
    {
        var offset = packetTicks - startTicks - writtenTicks;
        if (offset > MaxGapTicks || offset < -MaxGapTicks)
        {
            // Never write minutes of zeros (or drop minutes of audio) from one bad timestamp.
            ClockAnomalies++;
            return default;
        }

        if (offset > toleranceTicks)
        {
            return new PacketPlacement(ToFrames(offset, rate), 0);
        }

        if (offset < -toleranceTicks)
        {
            // The timeline is ahead of the packet (zeros were written for its time): drop the overlap.
            return new PacketPlacement(0, Math.Min(frames, ToFrames(-offset, rate)));
        }

        return default;
    }

    /// <summary>Zeros that bring the output up to <paramref name="nowTicks"/> minus <paramref name="slackTicks"/> (a packet
    /// may still arrive for that time).</summary>
    public long CatchUp(long nowTicks, long slackTicks, int rate)
    {
        var behind = nowTicks - slackTicks - startTicks - writtenTicks;
        return behind > 0 ? ToFrames(behind, rate) : 0;
    }

    public void Advance(long frames, int rate) => writtenTicks += (double)frames * TicksPerSecond / rate;

    private static long ToFrames(double ticks, int rate) => (long)(ticks * rate / TicksPerSecond);
}
