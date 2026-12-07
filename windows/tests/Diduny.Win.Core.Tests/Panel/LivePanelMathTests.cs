using Diduny.Win.Core.Panel;
using Diduny.Win.Core.Tests.TestSupport;

namespace Diduny.Win.Core.Tests.Panel;

// Port of: DevFeedbackDetailTests.normalSpeechReachesWellUpTheMeter, OutcomeStateTests.dictationStopBarFillsOverOnePointFourSeconds
// (DidunyTests/OutcomeStateTests.swift)
public sealed class LivePanelMathTests
{
    private static float Level(float db) => (db + 60) / 60;

    [Fact]
    public void Normal_speech_reaches_well_up_the_meter()
    {
        Assert.Equal(0, LiveAudioMeter.LitBars(Level(-58)));
        Assert.True(LiveAudioMeter.LitBars(Level(-30)) >= 4);
        Assert.True(LiveAudioMeter.DisplayLevel(Level(-20)) > 0.99f);
        Assert.Equal(5, LiveAudioMeter.LitBars(Level(0)));
    }

    [Fact]
    public void Bars_keep_a_minimum_height_and_dim_when_unlit()
    {
        Assert.Equal(4, LiveAudioMeter.BarHeight(0, 0));
        Assert.Equal(18, LiveAudioMeter.BarHeight(2, 1));
        Assert.Equal(0.35, LiveAudioMeter.BarOpacity(4, 0));
        Assert.Equal(1, LiveAudioMeter.BarOpacity(0, 1));
    }

    [Fact]
    public void Dictation_stop_bar_fills_over_one_point_four_seconds()
    {
        Assert.Equal(0.5, StopProgressTiming.DictationFraction(0.7, textArrived: false), 9);
        Assert.Equal(1, StopProgressTiming.DictationFraction(3, textArrived: false));
        Assert.Equal(1, StopProgressTiming.DictationFraction(0.1, textArrived: true));
    }

    [Fact]
    public void Timer_text_is_minutes_and_seconds()
    {
        Assert.Equal("00:00", PanelTimerText.Elapsed(-1));
        Assert.Equal("00:07", PanelTimerText.Elapsed(7.9));
        Assert.Equal("06:22", PanelTimerText.Elapsed(382));
    }

    [Fact]
    public void Live_text_applies_at_most_once_per_interval_and_keeps_the_latest()
    {
        var scheduler = new ManualScheduler();
        var applied = new List<string>();
        var coalescer = new LiveTextCoalescer(scheduler, scheduler, 0.1, (f, p) => applied.Add(f + "|" + p));

        coalescer.Push("a", "");
        Assert.Equal(["a|"], applied);

        scheduler.Advance(0.02);
        coalescer.Push("a", "b");
        scheduler.Advance(0.02);
        coalescer.Push("ab", "c");
        Assert.Single(applied);

        scheduler.Advance(0.06);
        Assert.Equal(["a|", "ab|c"], applied);

        // Quiet for longer than the interval: the next update applies at once.
        scheduler.Advance(0.5);
        coalescer.Push("abc", "");
        Assert.Equal(3, applied.Count);
    }

    [Fact]
    public void Reset_drops_the_pending_update()
    {
        var scheduler = new ManualScheduler();
        var applied = new List<string>();
        var coalescer = new LiveTextCoalescer(scheduler, scheduler, 0.1, (f, _) => applied.Add(f));
        coalescer.Push("a", "");
        coalescer.Push("ab", "");
        coalescer.Reset();
        scheduler.Advance(1);
        Assert.Equal(["a"], applied);
    }
}
