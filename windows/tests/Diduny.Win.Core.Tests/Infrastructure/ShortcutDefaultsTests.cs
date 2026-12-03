using Diduny.Win.Core.Gestures;
using Diduny.Win.Core.Shortcuts;

namespace Diduny.Win.Core.Tests.Infrastructure;

/// <summary>Every timing in code comes from shared/shortcuts.json (v4). These tests fail when the two drift.</summary>
public sealed class ShortcutDefaultsTests
{
    private static readonly ShortcutDefaults Defaults = ShortcutDefaults.Shared;

    [Fact]
    public void Version_is_4() => Assert.Equal(4, Defaults.Version);

    [Fact]
    public void Push_to_talk_timings_match()
    {
        Assert.Equal(PushToTalkGesture.ToggleTapThreshold, Defaults.Seconds("dictation", "tapWindowMs"));
        Assert.Equal(PushToTalkGesture.StartCooldown, Defaults.Seconds("dictation", "startCooldownMs"));
        Assert.Equal(PushToTalkGesture.ToggleTapThreshold, Defaults.Seconds("voiceTranslation", "tapWindowMs"));
        Assert.Equal(PushToTalkGesture.StartCooldown, Defaults.Seconds("voiceTranslation", "startCooldownMs"));
        Assert.Equal(1.0, Defaults.Seconds("dictation", "holdStartDelayMs"));
        Assert.Equal(["RightAlt"], Defaults.Keys("dictation"));
        Assert.Equal(["RightShift"], Defaults.Keys("voiceTranslation"));
        Assert.False(Defaults.Windows("voiceTranslation")!.Value.GetProperty("hold").GetBoolean());
    }

    [Fact]
    public void Modifier_tap_timings_match()
    {
        Assert.Equal(ModifierTapGesture.DefaultThreshold, Defaults.Seconds("translateInPlace", "tapWindowMs"));
        Assert.Equal(ModifierTapGesture.ConvertThreshold, Defaults.Seconds("swapSelectionLayout", "tapWindowMs"));
        Assert.Equal(["LeftCtrl", "LeftAlt"], Defaults.Keys("translateInPlace"));
        Assert.Equal(["Ctrl", "Shift"], Defaults.Keys("swapSelectionLayout"));
    }

    [Fact]
    public void Cancel_and_chord_timings_match()
    {
        Assert.Equal(EscapeCancelCounter.PressThreshold, Defaults.Seconds("cancel", "tapWindowMs"));
        Assert.Equal(3, Defaults.Int("cancel", "taps"));
        foreach (var id in new[] { "meeting", "translateSelectedText", "addChapter", "historyPalette" })
        {
            Assert.Equal(PressCounter.HotkeyWindow, Defaults.Seconds(id, "pressWindowMs"));
            Assert.Equal(["LeftCtrl", "LeftAlt"], Defaults.Keys(id).Take(2));
        }
    }

    [Fact]
    public void Meeting_translation_has_no_Windows_default() => Assert.Null(Defaults.Windows("meetingTranslation"));
}
