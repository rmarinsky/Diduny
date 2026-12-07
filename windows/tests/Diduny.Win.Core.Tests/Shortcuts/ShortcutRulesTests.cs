using Diduny.Win.Core.Gestures;
using Diduny.Win.Core.Shortcuts;

namespace Diduny.Win.Core.Tests.Shortcuts;

/// <summary>The binding model, the v4 defaults, the system list (DECISIONS 9) and the duplicate check.</summary>
public sealed class ShortcutRulesTests
{
    private static readonly ShortcutKeys CtrlAltT = new ShortcutKeys.Chord(ModifierFamilies.Ctrl | ModifierFamilies.Alt, 0x14, false, 0x54);

    [Fact]
    public void Defaults_come_from_shortcuts_json()
    {
        Assert.Equal(new ShortcutKeys.Modifier(ModifierKey.RightAlt), ShortcutRules.Default(ShortcutAction.Dictation));
        Assert.Equal(new ShortcutKeys.Modifier(ModifierKey.RightShift), ShortcutRules.Default(ShortcutAction.VoiceTranslation));
        Assert.Equal(new ShortcutKeys.Pair(ModifierFamilies.Ctrl | ModifierFamilies.Alt), ShortcutRules.Default(ShortcutAction.TranslateInPlace));
        Assert.Equal(new ShortcutKeys.Pair(ModifierFamilies.Ctrl | ModifierFamilies.Shift), ShortcutRules.Default(ShortcutAction.SwapSelectionLayout));
        Assert.Equal(ShortcutRules.Escape, ShortcutRules.Default(ShortcutAction.Cancel));
        Assert.True(ShortcutRules.Default(ShortcutAction.TranslateSelectedText).SameKeys(CtrlAltT));
        Assert.Equal(0x32u, ((ShortcutKeys.Chord)ShortcutRules.Default(ShortcutAction.Meeting)).ScanCode);
    }

    [Theory]
    [InlineData("rightAlt")]
    [InlineData("ctrl+alt")]
    [InlineData("ctrl+shift")]
    [InlineData("ctrl+alt+sc14/54")]
    [InlineData("sc01/1b")]
    [InlineData("ctrl+sce01c/0d")]
    public void Keys_round_trip_as_text(string text)
    {
        var keys = ShortcutKeys.Parse(text);
        Assert.NotNull(keys);
        Assert.Equal(text, keys.Serialize());
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("ctrl")]
    [InlineData("banana")]
    [InlineData("ctrl+alt+sc00/54")]
    [InlineData("ctrl+rightAlt")]
    public void Bad_text_reads_as_no_keys(string? text) => Assert.Null(ShortcutKeys.Parse(text));

    [Fact]
    public void Extended_keys_differ_from_their_plain_twins()
    {
        var enter = new ShortcutKeys.Chord(ModifierFamilies.Ctrl, 0x1C, false, 0x0D);
        var numpadEnter = enter with { Extended = true };
        Assert.False(enter.SameKeys(numpadEnter));
        Assert.True(enter.SameKeys(enter with { VirtualKey = 0x99 }));
    }

    public static TheoryData<ShortcutKeys> SystemShortcuts => new()
    {
        new ShortcutKeys.Modifier(ModifierKey.LeftWin),
        new ShortcutKeys.Modifier(ModifierKey.RightWin),
        new ShortcutKeys.Pair(ModifierFamilies.Win | ModifierFamilies.Alt),
        new ShortcutKeys.Pair(ModifierFamilies.Alt | ModifierFamilies.Shift),
        new ShortcutKeys.Chord(ModifierFamilies.Win, 0x39, false, 0x20),
        new ShortcutKeys.Chord(ModifierFamilies.Win, 0x23, false, 0x48),
        new ShortcutKeys.Chord(ModifierFamilies.Win | ModifierFamilies.Alt, 0x13, false, 0x52),
        new ShortcutKeys.Chord(ModifierFamilies.Alt, 0x0F, false, 0x09),
        new ShortcutKeys.Chord(ModifierFamilies.Ctrl | ModifierFamilies.Alt, 0x53, true, 0x2E),
    };

    [Theory]
    [MemberData(nameof(SystemShortcuts))]
    public void System_shortcuts_are_refused(ShortcutKeys keys) => Assert.True(ShortcutRules.IsSystemShortcut(keys));

    [Fact]
    public void The_v4_defaults_are_not_system_shortcuts()
    {
        Assert.All(ShortcutActions.All.Where(a => a.HasDefault()), a => Assert.False(ShortcutRules.IsSystemShortcut(ShortcutRules.Default(a))));
        Assert.False(ShortcutRules.IsSystemShortcut(new ShortcutKeys.Modifier(ModifierKey.RightCtrl)));
    }

    [Fact]
    public void A_key_of_another_action_is_a_duplicate_even_when_that_action_is_off()
    {
        var all = ShortcutActions.All.ToDictionary(a => a, a => a.HasDefault() ? ShortcutRules.Default(a) : (ShortcutKeys?)null);
        Assert.Equal(ShortcutAction.VoiceTranslation, ShortcutRules.DuplicateOf(ShortcutAction.Dictation, new ShortcutKeys.Modifier(ModifierKey.RightShift), all));
        Assert.Equal(ShortcutAction.TranslateSelectedText, ShortcutRules.DuplicateOf(ShortcutAction.Meeting, CtrlAltT, all));
        Assert.Equal(ShortcutAction.SwapSelectionLayout, ShortcutRules.DuplicateOf(ShortcutAction.TranslateInPlace, new ShortcutKeys.Pair(ModifierFamilies.Ctrl | ModifierFamilies.Shift), all));
        Assert.Null(ShortcutRules.DuplicateOf(ShortcutAction.TranslateSelectedText, CtrlAltT, all));
        Assert.Null(ShortcutRules.DuplicateOf(ShortcutAction.Dictation, new ShortcutKeys.Modifier(ModifierKey.RightCtrl), all));
    }

    [Fact]
    public void Shift_keys_never_hold_and_pairs_need_two_taps()
    {
        Assert.False(ShortcutRules.HoldAllowed(ModifierKey.RightShift));
        Assert.True(ShortcutRules.HoldAllowed(ModifierKey.RightAlt));
        Assert.Equal([2, 3], ShortcutRules.PressCounts(ShortcutAction.TranslateInPlace));
        Assert.Equal([1, 2, 3], ShortcutRules.PressCounts(ShortcutAction.TranslateSelectedText));
    }

    [Fact]
    public void Each_action_accepts_its_own_kind_of_keys()
    {
        Assert.True(ShortcutAction.Cancel.Accepts(CtrlAltT));
        Assert.True(ShortcutAction.TranslateSelectedText.Accepts(ShortcutRules.Escape));
        Assert.False(ShortcutAction.Dictation.Accepts(CtrlAltT));
        Assert.False(ShortcutAction.TranslateInPlace.Accepts(new ShortcutKeys.Modifier(ModifierKey.LeftAlt)));
    }
}
