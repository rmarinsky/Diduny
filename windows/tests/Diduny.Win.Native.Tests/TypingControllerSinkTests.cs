using Diduny.Win.Core.Typing.Papuga;
using Diduny.Win.Native.Input.Typing;

namespace Diduny.Win.Native.Tests;

/// <summary>P8 integration: S3's worker input mapped onto S2's controller types (spec 13 sections 2.1, 9).</summary>
public sealed class TypingControllerSinkTests
{
    [Fact]
    public void AltGr_and_caps_lock_are_not_controller_modifiers()
    {
        Assert.Equal(TypingModifiers.None, TypingControllerSink.Map(HookModifiers.AltGr | HookModifiers.CapsLock));
        Assert.Equal(
            TypingModifiers.Ctrl | TypingModifiers.Alt | TypingModifiers.Shift | TypingModifiers.Win,
            TypingControllerSink.Map(HookModifiers.Ctrl | HookModifiers.Alt | HookModifiers.Shift | HookModifiers.Win));
        Assert.True(new TypingKey(0x22, "g", TypingControllerSink.Map(HookModifiers.Ctrl), 0, "x").IsChord);
        Assert.False(new TypingKey(0x22, "п", TypingControllerSink.Map(HookModifiers.AltGr), 0, "x").IsChord);
    }

    [Fact]
    public void Built_in_rules_map_to_the_mac_app_policy()
    {
        Assert.Null(TypingControllerSink.Map(WindowsBuiltInPolicy.None));
        Assert.Equal(AutoFixAppPolicy.SuggestOnly, TypingControllerSink.Map(WindowsAppPolicy.For("windowsterminal.exe", false, false).Policy));
        Assert.Equal(AutoFixAppPolicy.Disabled, TypingControllerSink.Map(WindowsAppPolicy.For("keepass.exe", false, false).Policy));
        Assert.Equal(AutoFixAppPolicy.Disabled, TypingControllerSink.Map(WindowsAppPolicy.For("notepad.exe", elevated: true, false).Policy));
        Assert.Null(TypingControllerSink.Map(WindowsAppPolicy.For("notepad.exe", false, false).Policy));
    }
}
