using Diduny.Win.Core.Gestures;
using Mods = Diduny.Win.Core.Gestures.ModifierTapGesture.Modifiers;

namespace Diduny.Win.Core.Tests.Gestures;

// Port of: InplaceTranslationTests (DidunyTests/InplaceTranslationTests.swift), the gesture parts only.
// Mac Option -> Windows Alt, Mac Command -> Windows Ctrl; the default chord is Ctrl+Alt (shortcuts.json v4).
//
// Not ported (Mac-only types, or types that do not exist in Diduny.Win.Core yet):
// - InplaceTranslationGestureTests.keyTakenByPushToTalkCancelsTheTapWhileTheOtherSideStillWorks,
//   .modifierMappingIgnoresCapsLockAndFlagsOtherModifiers: test InplaceTranslationHotkeyMonitor.modifiers(from:),
//   the NSEvent flag mapping. On Windows that mapping is KeyboardGestureEngine.InplaceModifiers (Diduny.Win.Native).
// - InplaceTranslationAnchorTests (6 tests): AppKit/AX screen geometry of the badge panel.
// - InplaceTranslationPolicyTests (6 tests): InplaceTranslationService toasts and timeout, PushToTalkKey
//   reserved/blocks helpers; none of these are ported to Core yet.
// - InplaceTranslationDirectionTests, InplaceTranslationPairDirectionTests (T5-IP-09): language detection in
//   InplaceTranslationService, not ported yet.
// - InplaceTranslationConfiguredGestureTests.pushToTalkBlocksChordFamilies (T5-IP-07): PushToTalkKey helpers,
//   not ported yet. The modifier-mapping half of T5-IP-03 is skipped for the same reason as above.
// - InplaceTranslationMonitorTests (9 tests, T5-IP-01/06/08): InplaceTranslationHotkeyMonitor on a fake key
//   source and the Carbon registrar; the Windows monitor is the keyboard hook in Diduny.Win.Native.

/// <summary>Port of: InplaceTranslationGestureTests.</summary>
public sealed class InplaceTranslationGestureTests
{
    private const Mods Both = Mods.Alt | Mods.Ctrl;

    // Windows: new ModifierTapGesture() on a struct is default(...) (threshold 0, no chord), so the tests
    // always call the constructor with an argument.
    private static ModifierTapGesture Make() => new(ModifierTapGesture.DefaultThreshold);

    /// <summary>A full tap (Alt down, Ctrl down, Alt up, Ctrl up) starting at t; returns whether it completed the gesture.</summary>
    private static bool Tap(ref ModifierTapGesture g, double t, double hold = 0.08)
    {
        _ = g.ModifiersChanged(Mods.Alt, t);
        _ = g.ModifiersChanged(Both, t + 0.01);
        _ = g.ModifiersChanged(Mods.Ctrl, t + hold);
        return g.ModifiersChanged(Mods.None, t + hold + 0.01);
    }

    [Fact]
    public void DefaultChordIsCtrlAlt()
    {
        var g = Make();
        Assert.Equal(Mods.CtrlAlt, g.Chord);
        Assert.Equal(2, g.PressCount);
        Assert.Equal(0.35, g.Threshold);
    }

    [Fact]
    public void TwoQuickTapsTrigger()
    {
        var g = Make();
        Assert.False(Tap(ref g, 0));
        Assert.True(Tap(ref g, 0.2));
    }

    [Fact]
    public void SingleTapDoesNothing()
    {
        var g = Make();
        Assert.False(Tap(ref g, 0));
        // A later lone tap after the timeout is again just a first tap.
        Assert.False(Tap(ref g, 2));
    }

    [Fact]
    public void SecondTapAfterTimeoutStartsNewGesture()
    {
        var g = Make();
        Assert.False(Tap(ref g, 0));
        Assert.False(Tap(ref g, 0.6));
        Assert.True(Tap(ref g, 0.8));
    }

    [Fact]
    public void KeyDownBetweenTapsCancels()
    {
        var g = Make();
        _ = Tap(ref g, 0);
        _ = g.KeyDown();
        Assert.False(Tap(ref g, 0.2));
    }

    [Fact]
    public void KeyDownDuringTapCancels()
    {
        // Ctrl+Alt+T: both held, then a letter, then release.
        var g = Make();
        _ = g.ModifiersChanged(Both, 0);
        _ = g.KeyDown();
        _ = g.ModifiersChanged(Mods.None, 0.1);
        Assert.False(Tap(ref g, 0.2));
    }

    [Fact]
    public void ExtraModifierCancels()
    {
        var g = Make();
        _ = Tap(ref g, 0);
        _ = g.ModifiersChanged(Both | Mods.Other, 0.2);
        _ = g.ModifiersChanged(Mods.None, 0.25);
        Assert.False(g.ModifiersChanged(Both, 0.3));
        Assert.False(g.ModifiersChanged(Mods.None, 0.35));
    }

    [Fact]
    public void TriggersOnlyOnceUntilNextDoubleTap()
    {
        var g = Make();
        _ = Tap(ref g, 0);
        Assert.True(Tap(ref g, 0.2));
        Assert.False(Tap(ref g, 0.3));
        Assert.True(Tap(ref g, 0.45));
    }
}

/// <summary>Port of: InplaceTranslationConfiguredGestureTests (WP-15, test-plan T5-IP-02 to T5-IP-05).</summary>
public sealed class InplaceTranslationConfiguredGestureTests
{
    /// <summary>One tap of <paramref name="chord"/>: all chord keys down at t, all up at t + 0.08.</summary>
    private static bool Tap(ref ModifierTapGesture g, Mods chord, double t)
    {
        _ = g.ModifiersChanged(chord, t);
        return g.ModifiersChanged(Mods.None, t + 0.08);
    }

    [Fact]
    public void T5_IP_02_WindowBoundary()
    {
        var early = new ModifierTapGesture(ModifierTapGesture.DefaultThreshold);
        Assert.False(Tap(ref early, Mods.CtrlAlt, 0));
        Assert.True(Tap(ref early, Mods.CtrlAlt, 0.34));

        var late = new ModifierTapGesture(ModifierTapGesture.DefaultThreshold);
        Assert.False(Tap(ref late, Mods.CtrlAlt, 0));
        Assert.False(Tap(ref late, Mods.CtrlAlt, 0.35));
        Assert.True(Tap(ref late, Mods.CtrlAlt, 0.5)); // The 0.35 s press was the first of a new gesture.
    }

    [Fact]
    public void T5_IP_03_ConfiguredChord()
    {
        // Mac: the default Option+Command does nothing, a configured Control+Option triggers. Windows: the
        // default is Ctrl+Alt, so the configured chord here is Alt+Shift.
        const Mods altShift = Mods.Alt | Mods.Shift;
        var g = new ModifierTapGesture(chord: altShift, pressCount: 2);
        Assert.False(Tap(ref g, Mods.CtrlAlt, 0));
        Assert.False(Tap(ref g, Mods.CtrlAlt, 0.1));
        Assert.False(Tap(ref g, altShift, 2));
        Assert.True(Tap(ref g, altShift, 2.1));
    }

    [Fact]
    public void T5_IP_04_ConfiguredCountThree()
    {
        var g = new ModifierTapGesture(chord: Mods.CtrlAlt, pressCount: 3);
        Assert.False(Tap(ref g, Mods.CtrlAlt, 0));
        Assert.False(Tap(ref g, Mods.CtrlAlt, 0.2));
        Assert.False(Tap(ref g, Mods.CtrlAlt, 2));
        Assert.False(Tap(ref g, Mods.CtrlAlt, 2.2));
        Assert.False(Tap(ref g, Mods.CtrlAlt, 3));
        Assert.False(Tap(ref g, Mods.CtrlAlt, 3.2));
        Assert.True(Tap(ref g, Mods.CtrlAlt, 3.4));
    }

    [Fact]
    public void T5_IP_05_SinglePressOnModifierChordReadsAsTwo()
    {
        Assert.Equal(2, new ModifierTapGesture(chord: Mods.CtrlAlt, pressCount: 1).PressCount);
        var g = new ModifierTapGesture(chord: Mods.CtrlAlt, pressCount: 1);
        Assert.False(Tap(ref g, Mods.CtrlAlt, 0));
        Assert.True(Tap(ref g, Mods.CtrlAlt, 0.2));
    }

    [Fact]
    public void Windows_ChordDownPressReportsThePressNumber()
    {
        var g = new ModifierTapGesture(chord: Mods.CtrlAlt, pressCount: 2);
        Assert.Equal(0, g.ChordDownPress);
        _ = g.ModifiersChanged(Mods.CtrlAlt, 0);
        Assert.Equal(1, g.ChordDownPress);
        _ = g.ModifiersChanged(Mods.None, 0.05);
        Assert.Equal(0, g.ChordDownPress);
        _ = g.ModifiersChanged(Mods.CtrlAlt, 0.2);
        Assert.Equal(2, g.ChordDownPress);
        Assert.True(g.ModifiersChanged(Mods.None, 0.25));
        Assert.Equal(0, g.ChordDownPress);
    }
}
