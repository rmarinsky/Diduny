using System.Globalization;
using Diduny.Win.Core.Time;

namespace Diduny.Win.Core.Panel;

// Port of: LiveAudioMeter (Diduny/Features/DictationOverlay/LivePanelPieces.swift)

/// <summary>The five level bars of the waveform circle (spec 04 section 5.1, M15).</summary>
public static class LiveAudioMeter
{
    public const int BarCount = 5;

    /// <summary>Base heights in epx, gap 3, bar width 3.</summary>
    public static readonly double[] BaseHeights = [8, 13, 18, 13, 8];

    /// <summary>The level spans -60 to 0 dB, but speech close to a mic sits near -30 dB. The scale covers -50 dB
    /// (quiet room) to -20 dB (loud speech).</summary>
    public static float DisplayLevel(float level) => Math.Max(0, Math.Min((level - 0.167f) / 0.5f, 1));

    /// <summary>How many of the five bars are lit: 4 at -30 dB, none in silence.</summary>
    public static int LitBars(float level)
    {
        var shown = DisplayLevel(level);
        var count = 0;
        for (var i = 0; i < BarCount; i++)
        {
            if (shown >= Threshold(i))
            {
                count++;
            }
        }

        return count;
    }

    public static float Threshold(int index) => (index + 1) / 7f;

    public static double BarHeight(int index, float level) => Math.Max(4, Math.Max(0.08f, DisplayLevel(level)) * BaseHeights[index]);

    /// <summary>Unlit bars at 35% opacity.</summary>
    public static double BarOpacity(int index, float level) => DisplayLevel(level) >= Threshold(index) ? 1 : 0.35;
}

// Port of: StopProgressTiming (Diduny/Features/EdgeCommandPanel/EdgeCommandOutcome.swift)

/// <summary>Dictation has no real fraction after Stop: the bar fills linearly over 1.4 s and waits at 95% until the
/// text arrives (spec 04 section 5.4, 02 Q13 default).</summary>
public static class StopProgressTiming
{
    public const double DictationFill = 1.4;

    /// <summary>The live panel caps the bar here while the text has not arrived.</summary>
    public const double WaitingCap = 0.95;

    public static double DictationFraction(double elapsed, bool textArrived) =>
        textArrived ? 1 : Math.Min(Math.Max(elapsed / DictationFill, 0), 1);
}

// Port of: LivePanelTimer.elapsed (Diduny/Features/DictationOverlay/LivePanelPieces.swift)

public static class PanelTimerText
{
    /// <summary>"06:22".</summary>
    public static string Elapsed(double seconds)
    {
        var s = Math.Max(0, (int)seconds);
        return string.Create(CultureInfo.InvariantCulture, $"{s / 60:00}:{s % 60:00}");
    }
}

/// <summary>
/// Coalesces live transcript updates to at most one per <c>interval</c> (100 ms for the edge panel). The first update
/// after a quiet period applies at once; later ones within the interval are merged and the latest applies when the
/// interval ends, so the last text is never lost. Not thread-safe: call it on the scheduler's thread.
/// </summary>
public sealed class LiveTextCoalescer(IDelayScheduler scheduler, IMonotonicClock clock, double interval, Action<string, string> apply)
{
    private string finalText = string.Empty;
    private string provisionalText = string.Empty;
    private IScheduledWork? pending;
    private double lastApplied = double.NegativeInfinity;

    public void Push(string final, string provisional)
    {
        finalText = final;
        provisionalText = provisional;
        if (pending is not null)
        {
            return;
        }

        var wait = interval - (clock.Now - lastApplied);
        if (wait <= 0)
        {
            Flush();
            return;
        }

        pending = scheduler.Schedule(wait, Flush);
    }

    /// <summary>Drops a pending update (the panel left the live view).</summary>
    public void Reset()
    {
        pending?.Cancel();
        pending = null;
        lastApplied = double.NegativeInfinity;
        finalText = string.Empty;
        provisionalText = string.Empty;
    }

    private void Flush()
    {
        pending = null;
        lastApplied = clock.Now;
        apply(finalText, provisionalText);
    }
}
