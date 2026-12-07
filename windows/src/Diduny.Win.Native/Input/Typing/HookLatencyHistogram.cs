using System.Diagnostics;
using System.Globalization;

namespace Diduny.Win.Native.Input.Typing;

/// <summary>
/// <c>hook_ms</c> (spec 13 section 2.1): how long the keyboard hook callback took, in buckets of 0.1, 0.5, 1, 2, 5, 10 and
/// 50 ms (and above), plus the maximum. Written on the hook thread with no allocation and no lock; read from any thread
/// (a read may be one event behind). Durations only, never a key.
/// </summary>
public sealed class HookLatencyHistogram
{
    /// <summary>The upper bounds of the buckets, in ms. The last bucket has no bound.</summary>
    public static readonly double[] BoundsMs = [0.1, 0.5, 1, 2, 5, 10, 50];

    private readonly long[] boundsTicks;
    private readonly long[] counts = new long[BoundsMs.Length + 1];
    private long maxTicks;
    private long total;

    public HookLatencyHistogram()
    {
        boundsTicks = [.. BoundsMs.Select(ms => (long)Math.Ceiling(ms * Stopwatch.Frequency / 1000.0))];
    }

    /// <summary>Hook thread: one callback that took <paramref name="elapsedTicks"/> Stopwatch ticks.</summary>
    public void Record(long elapsedTicks)
    {
        var i = 0;
        while (i < boundsTicks.Length && elapsedTicks > boundsTicks[i])
        {
            i++;
        }

        Interlocked.Increment(ref counts[i]);
        Interlocked.Increment(ref total);
        if (elapsedTicks > Volatile.Read(ref maxTicks))
        {
            Volatile.Write(ref maxTicks, elapsedTicks);
        }
    }

    public HookLatencySnapshot Snapshot()
    {
        var copy = new long[counts.Length];
        for (var i = 0; i < copy.Length; i++)
        {
            copy[i] = Volatile.Read(ref counts[i]);
        }

        return new HookLatencySnapshot(copy, Volatile.Read(ref total), Volatile.Read(ref maxTicks) * 1000.0 / Stopwatch.Frequency);
    }
}

/// <summary>A copy of <see cref="HookLatencyHistogram"/>. <see cref="Counts"/> has one more entry than the bounds.</summary>
public sealed record HookLatencySnapshot(IReadOnlyList<long> Counts, long Total, double MaxMs)
{
    /// <summary>The upper bound of the bucket that holds the given quantile (an upper estimate); infinity for the open
    /// bucket; 0 with no events.</summary>
    public double QuantileUpperBoundMs(double quantile)
    {
        if (Total == 0)
        {
            return 0;
        }

        var target = (long)Math.Ceiling(quantile * Total);
        long seen = 0;
        for (var i = 0; i < Counts.Count; i++)
        {
            seen += Counts[i];
            if (seen >= target)
            {
                return i < HookLatencyHistogram.BoundsMs.Length ? HookLatencyHistogram.BoundsMs[i] : double.PositiveInfinity;
            }
        }

        return double.PositiveInfinity;
    }

    /// <summary>"n=… max=…ms p99≤…ms buckets=a/b/c/…" for the log. Numbers only.</summary>
    public string Describe() => string.Create(
        CultureInfo.InvariantCulture,
        $"n={Total} max={MaxMs:0.000}ms p99<={QuantileUpperBoundMs(0.99)}ms buckets={string.Join('/', Counts)}");
}
