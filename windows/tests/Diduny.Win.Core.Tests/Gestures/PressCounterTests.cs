using Diduny.Win.Core.Gestures;

namespace Diduny.Win.Core.Tests.Gestures;

// Port of: PressCounterTests (DidunyTests/PressCounterTests.swift)
// Press rules shared by every chord hotkey (test-plan 3.4): 0.35 s, strict, from the last press.
public sealed class PressCounterTests
{
    private static bool[] Presses(double[] times, int required)
    {
        var counter = default(PressCounter);
        return [.. times.Select(t => counter.Register(t, required, PressCounter.HotkeyWindow))];
    }

    [Fact]
    public void HotkeyWindowIs350Ms() => Assert.Equal(0.35, PressCounter.HotkeyWindow);

    [Fact]
    public void T5_HK_01_CountOneTriggersEveryPress() =>
        Assert.Equal([true, true], Presses([0, 0.1], required: 1));

    [Fact]
    public void T5_HK_02_CountTwoTriggersOnSecondPressAndResets() =>
        Assert.Equal([false, true, false], Presses([0, 0.2, 0.3], required: 2));

    [Fact]
    public void T5_HK_03_WindowBoundaryIsStrict()
    {
        Assert.Equal([false, true], Presses([0, 0.349], required: 2));
        Assert.Equal([false, false], Presses([0, 0.350], required: 2));
    }

    [Fact]
    public void T5_HK_04_CountThree()
    {
        Assert.Equal([false, false, true], Presses([0, 0.2, 0.4], required: 3));
        Assert.Equal([false, false, false], Presses([0, 0.2, 0.6], required: 3));
    }

    [Fact]
    public void T5_HK_05_WindowRunsFromLastPress() =>
        Assert.Equal([false, false, true], Presses([0, 0.34, 0.68], required: 3));

    [Fact]
    public void T5_HK_10_ChangingCountMidSequenceTriggersAndResets()
    {
        var counter = default(PressCounter);
        bool[] results =
        [
            counter.Register(0, 3, 0.35),
            counter.Register(0.1, 3, 0.35),
            counter.Register(0.2, 1, 0.35),
            // The sequence was reset, so 3x needs three new presses.
            counter.Register(0.3, 3, 0.35),
            counter.Register(0.4, 3, 0.35),
            counter.Register(0.5, 3, 0.35),
        ];
        Assert.Equal([false, false, true, false, false, true], results);
    }

    [Fact]
    public void ResetStartsNewSequence()
    {
        var counter = default(PressCounter);
        _ = counter.Register(0, 2, 0.35);
        counter.Reset();
        Assert.False(counter.Register(0.1, 2, 0.35));
    }
}
