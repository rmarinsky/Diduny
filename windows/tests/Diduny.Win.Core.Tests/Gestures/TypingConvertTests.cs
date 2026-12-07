using Diduny.Win.Core.Gestures;
using Diduny.Win.Core.Tests.TestSupport;
using Mods = Diduny.Win.Core.Gestures.ModifierTapGesture.Modifiers;

namespace Diduny.Win.Core.Tests.Gestures;

// Port of: TypingConvertTests (DidunyTests/TypingConvertTests.swift), the gesture parts.
// Convert: the pair pressed twice, and push-to-talk never taking that gesture as its own (rule R1).
// Mac pair Option+Shift -> Windows Ctrl+Shift (ModifierTapGesture.ConvertThreshold, Modifiers.CtrlShift).
// Mac push-to-talk key Right Option (a key of the pair) -> Windows Right Ctrl.
//
// Not ported (TypingConvertMonitor and its key source live in Diduny.Win.Native as KeyboardGestureEngine):
// - captureSessionBlocks: the capture check is in the monitor, not in the gesture.
// - listenNilStops: the monitor's key-source subscription.
public sealed class TypingConvertTests
{
    private readonly ShortcutCaptureSession session = new();

    private static ModifierTapGesture MakeConvert(int pressCount = 2) =>
        new(ModifierTapGesture.ConvertThreshold, Mods.CtrlShift, pressCount);

    /// <summary>Ctrl then Shift down, Ctrl up, Shift up; returns whether the last change fired.</summary>
    private static bool PairPress(ref ModifierTapGesture g, double t)
    {
        var fired = g.ModifiersChanged(Mods.Ctrl, t);
        fired |= g.ModifiersChanged(Mods.CtrlShift, t + 0.02);
        fired |= g.ModifiersChanged(Mods.Shift, t + 0.06);
        fired |= g.ModifiersChanged(Mods.None, t + 0.07);
        return fired;
    }

    [Fact]
    public void ConvertThresholdIs400Ms() => Assert.Equal(0.4, ModifierTapGesture.ConvertThreshold);

    [Fact]
    public void PairTwiceFires()
    {
        var g = MakeConvert();
        var fired = 0;
        fired += PairPress(ref g, 1.0) ? 1 : 0;
        Assert.Equal(0, fired);
        fired += PairPress(ref g, 1.2) ? 1 : 0;
        Assert.Equal(1, fired);
    }

    [Fact]
    public void PairThreeTimes()
    {
        // 3x: two presses fire nothing, the third inside 0.4 s of the second fires once.
        var g = MakeConvert(pressCount: 3);
        var fired = 0;
        fired += PairPress(ref g, 1.0) ? 1 : 0;
        fired += PairPress(ref g, 1.2) ? 1 : 0;
        Assert.Equal(0, fired);
        fired += PairPress(ref g, 1.4) ? 1 : 0;
        Assert.Equal(1, fired);

        // A third press too late starts over.
        fired += PairPress(ref g, 3.0) ? 1 : 0;
        fired += PairPress(ref g, 3.2) ? 1 : 0;
        fired += PairPress(ref g, 3.7) ? 1 : 0;
        Assert.Equal(1, fired);
    }

    [Fact]
    public void OneCountsAsTwo()
    {
        var g = MakeConvert(pressCount: 1);
        Assert.Equal(2, g.PressCount);
        Assert.False(PairPress(ref g, 1.0));
        Assert.True(PairPress(ref g, 1.2));
    }

    [Fact]
    public void PressCountChangeRearms()
    {
        // Mac: listen(for:pressCount:) builds a new gesture. Windows: KeyboardGestureEngine does the same.
        var g = MakeConvert();
        Assert.False(PairPress(ref g, 0.8));
        g = MakeConvert(pressCount: 3);
        Assert.False(PairPress(ref g, 1.0));
        Assert.False(PairPress(ref g, 1.2));
    }

    [Fact]
    public void OnceOrSlowFiresNothing()
    {
        var g = MakeConvert();
        Assert.False(PairPress(ref g, 1.0));
        Assert.False(PairPress(ref g, 1.5));
    }

    [Fact]
    public void KeyDownResets()
    {
        var g = MakeConvert();
        Assert.False(PairPress(ref g, 1.0));
        _ = g.KeyDown();
        Assert.False(PairPress(ref g, 1.2));
    }

    // R1

    private (PushToTalkGesture Ptt, ManualScheduler Scheduler) MakePushToTalk(bool convertOn, bool hold, bool toggle)
    {
        var scheduler = new ManualScheduler();
        var ptt = new PushToTalkGesture(scheduler, session)
        {
            SelectedKey = ModifierKey.RightCtrl,
            HoldModeEnabled = hold,
            ToggleModeEnabled = toggle,
            ToggleTapCount = 2,
            HoldStartDelaySeconds = 0.5,
            ConvertPair = () => convertOn ? ModifierFamilies.Ctrl | ModifierFamilies.Shift : null,
        };
        ptt.Start();
        scheduler.Advance(0.5);
        return (ptt, scheduler);
    }

    /// <summary>Right Ctrl then Right Shift down, both up, as the hook reports them.</summary>
    private static void PairPress(PushToTalkGesture ptt, double t)
    {
        ptt.HandleKey(ModifierKey.RightCtrl, true, t, ModifierFamilies.Ctrl);
        ptt.HandleKey(ModifierKey.RightShift, true, t + 0.02, ModifierFamilies.Ctrl | ModifierFamilies.Shift);
        ptt.HandleKey(ModifierKey.RightCtrl, false, t + 0.06, ModifierFamilies.Shift);
        ptt.HandleKey(ModifierKey.RightShift, false, t + 0.07, ModifierFamilies.None);
    }

    [Fact]
    public void ConvertOnBlocksPushToTalk()
    {
        var (ptt, scheduler) = MakePushToTalk(convertOn: true, hold: true, toggle: true);
        int toggles = 0, starts = 0;
        ptt.OnToggle = () => toggles++;
        ptt.OnKeyDown = () => starts++;
        PairPress(ptt, 1.0);
        PairPress(ptt, 1.2);

        // Shift first, then Ctrl, held past the hold delay.
        ptt.HandleKey(ModifierKey.RightShift, true, 2.0, ModifierFamilies.Shift);
        ptt.HandleKey(ModifierKey.RightCtrl, true, 2.02, ModifierFamilies.Ctrl | ModifierFamilies.Shift);
        scheduler.Advance(1.0);
        Assert.Equal(0, toggles);
        Assert.Equal(0, starts);
    }

    [Fact]
    public void ConvertOffKeepsPushToTalk()
    {
        var (ptt, _) = MakePushToTalk(convertOn: false, hold: false, toggle: true);
        var toggles = 0;
        ptt.OnToggle = () => toggles++;
        PairPress(ptt, 1.0);
        PairPress(ptt, 1.2);
        Assert.Equal(1, toggles);
    }

    [Fact]
    public void LoneTapsStillToggle()
    {
        var (ptt, _) = MakePushToTalk(convertOn: true, hold: false, toggle: true);
        var toggles = 0;
        ptt.OnToggle = () => toggles++;
        foreach (var t in new[] { 1.0, 1.1 })
        {
            ptt.HandleKey(ModifierKey.RightCtrl, true, t, ModifierFamilies.Ctrl);
            ptt.HandleKey(ModifierKey.RightCtrl, false, t + 0.03, ModifierFamilies.None);
        }

        Assert.Equal(1, toggles);
    }
}
