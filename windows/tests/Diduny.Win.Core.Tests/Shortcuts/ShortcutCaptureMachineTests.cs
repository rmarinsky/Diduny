using Diduny.Win.Core.Gestures;
using Diduny.Win.Core.Shortcuts;

namespace Diduny.Win.Core.Tests.Shortcuts;

/// <summary>Port of the Mac ShortcutCaptureMachineTests, with the Windows modifier-key and key-chord modes.</summary>
public sealed class ShortcutCaptureMachineTests
{
    private static readonly CaptureKey Esc = new(ModifierKey.None, 0x01, false, 0x1B);
    private static readonly CaptureKey T = new(ModifierKey.None, 0x14, false, 0x54);
    private static readonly CaptureKey Tab = new(ModifierKey.None, 0x0F, false, 0x09);
    private static readonly CaptureKey Backspace = new(ModifierKey.None, 0x0E, false, 0x08);
    private static readonly CaptureKey F5 = new(ModifierKey.None, 0x3F, false, 0x74);

    private static CaptureKey Mod(ModifierKey key) => new(key, 0, false, 0);

    private static CaptureOutput Tap(ShortcutCaptureMachine m, params ModifierKey[] keys)
    {
        foreach (var k in keys)
        {
            Assert.Equal(CaptureOutput.Pending, m.Handle(Mod(k), true, false));
        }

        var last = CaptureOutput.Pending;
        foreach (var k in keys.Reverse())
        {
            last = m.Handle(Mod(k), false, false);
        }

        return last;
    }

    private static CaptureOutput Chord(ShortcutCaptureMachine m, CaptureKey key, params ModifierKey[] mods)
    {
        foreach (var k in mods)
        {
            m.Handle(Mod(k), true, false);
        }

        return m.Handle(key, true, false);
    }

    [Fact]
    public void Modifier_key_mode_records_one_modifier_pressed_alone()
    {
        var m = new ShortcutCaptureMachine(ShortcutKind.ModifierKey);
        Assert.Equal(new CaptureOutput.Commit(new ShortcutKeys.Modifier(ModifierKey.RightCtrl)), Tap(m, ModifierKey.RightCtrl));
        Assert.True(m.IsFinished);
    }

    [Fact]
    public void Modifier_key_mode_ignores_two_modifiers_and_rejects_a_letter()
    {
        var m = new ShortcutCaptureMachine(ShortcutKind.ModifierKey);
        Assert.Equal(CaptureOutput.Pending, Tap(m, ModifierKey.LeftCtrl, ModifierKey.LeftAlt));
        Assert.Equal(new CaptureOutput.Reject(CaptureRejection.ModifiersOnly), m.Handle(T, true, false));
        Assert.False(m.IsFinished);
        Assert.Equal(CaptureOutput.Abort, m.Handle(Esc, true, false));
    }

    [Fact]
    public void A_modifier_with_a_key_in_between_is_not_recorded()
    {
        var m = new ShortcutCaptureMachine(ShortcutKind.ModifierKey);
        m.Handle(Mod(ModifierKey.RightAlt), true, false);
        m.Handle(T, true, false);
        Assert.Equal(CaptureOutput.Pending, m.Handle(Mod(ModifierKey.RightAlt), false, false));
        Assert.Equal(new CaptureOutput.Commit(new ShortcutKeys.Modifier(ModifierKey.RightAlt)), Tap(m, ModifierKey.RightAlt));
    }

    [Fact]
    public void Pair_mode_records_two_families_pressed_together()
    {
        var m = new ShortcutCaptureMachine(ShortcutKind.ModifierPair);
        Assert.Equal(CaptureOutput.Pending, Tap(m, ModifierKey.LeftCtrl));
        var output = Tap(m, ModifierKey.RightShift, ModifierKey.LeftAlt);
        Assert.Equal(new CaptureOutput.Commit(new ShortcutKeys.Pair(ModifierFamilies.Alt | ModifierFamilies.Shift)), output);
    }

    [Fact]
    public void Chord_mode_records_a_key_with_Ctrl_or_Alt()
    {
        var m = new ShortcutCaptureMachine(ShortcutKind.KeyChord);
        var output = Chord(m, T, ModifierKey.LeftCtrl, ModifierKey.LeftAlt);
        Assert.Equal(new CaptureOutput.Commit(new ShortcutKeys.Chord(ModifierFamilies.Ctrl | ModifierFamilies.Alt, 0x14, false, 0x54)), output);
    }

    [Fact]
    public void Chord_mode_rejects_a_bare_key_and_Shift_only_and_aborts_on_Esc()
    {
        var m = new ShortcutCaptureMachine(ShortcutKind.KeyChord);
        Assert.Equal(new CaptureOutput.Reject(CaptureRejection.NeedsModifier), m.Handle(T, true, false));
        Assert.Equal(new CaptureOutput.Reject(CaptureRejection.NeedsModifier), Chord(m, T, ModifierKey.LeftShift));
        m.Handle(Mod(ModifierKey.LeftShift), false, false);
        Assert.Equal(new CaptureOutput.Commit(new ShortcutKeys.Chord(ModifierFamilies.None, 0x3F, false, 0x74)), m.Handle(F5, true, false));

        var other = new ShortcutCaptureMachine(ShortcutKind.KeyChord);
        Assert.Equal(CaptureOutput.Abort, other.Handle(Esc, true, false));
    }

    [Fact]
    public void Single_key_mode_takes_Esc_and_F_keys_bare_and_Backspace_restores_Esc()
    {
        Assert.Equal(new CaptureOutput.Commit(ShortcutRules.Escape), new ShortcutCaptureMachine(ShortcutKind.SingleKey).Handle(Esc, true, false));
        Assert.Equal(new CaptureOutput.Commit(ShortcutRules.Escape), new ShortcutCaptureMachine(ShortcutKind.SingleKey).Handle(Backspace, true, false));
        Assert.Equal(CaptureOutput.Abort, new ShortcutCaptureMachine(ShortcutKind.SingleKey).Handle(Tab, true, false));
        Assert.Equal(new CaptureOutput.Reject(CaptureRejection.NeedsModifier), new ShortcutCaptureMachine(ShortcutKind.SingleKey).Handle(T, true, false));
    }

    [Fact]
    public void Repeats_and_events_after_the_end_are_ignored()
    {
        var m = new ShortcutCaptureMachine(ShortcutKind.KeyChord);
        m.Handle(Mod(ModifierKey.LeftCtrl), true, false);
        Assert.Equal(CaptureOutput.Pending, m.Handle(T, true, isRepeat: true));
        Assert.IsType<CaptureOutput.Commit>(m.Handle(T, true, false));
        Assert.Equal(CaptureOutput.Pending, m.Handle(T, true, false));
        Assert.Equal(CaptureOutput.Pending, m.Abort());
    }
}
