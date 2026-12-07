using Diduny.Win.Core.Gestures;
using Diduny.Win.Core.Shortcuts;
using Diduny.Win.Core.Tests.TestSupport;
using Diduny.Win.Native.Input;

namespace Diduny.Win.Native.Tests;

/// <summary>
/// The hook decisions of spec 01 section 3.2 and the P0 exit check (00-plan.md), on synthetic hook events. The real
/// hook is checked on a desktop with spikes/Diduny.Win.Spikes (see windows/docs/p0-checklist.md).
/// </summary>
public sealed class KeyboardGestureEngineTests
{
    private readonly ManualScheduler scheduler = new();
    private readonly ShortcutCaptureSession session = new();
    private readonly Output output = new();
    private readonly KeyboardGestureEngine engine;
    private double now = 10;

    public KeyboardGestureEngineTests()
    {
        engine = new KeyboardGestureEngine(scheduler, session, output);
        engine.Configure(new GestureEngineConfig { LayoutToggleIsCtrlShift = true });
        scheduler.Advance(0.5); // start cooldown
        now += 0.5; // keep the event clock and the scheduler clock 10 s apart
    }

    private static readonly Dictionary<string, (uint Vk, uint Scan, bool Ext)> Keys = new()
    {
        ["ralt"] = (VirtualKeys.RightMenu, 0x38, true),
        ["lalt"] = (VirtualKeys.LeftMenu, 0x38, false),
        ["lctrl"] = (VirtualKeys.LeftControl, 0x1D, false),
        ["rctrl"] = (VirtualKeys.RightControl, 0x1D, true),
        ["altgrctrl"] = (VirtualKeys.LeftControl, 0x21D, false),
        ["lshift"] = (VirtualKeys.LeftShift, 0x2A, false),
        ["rshift"] = (VirtualKeys.RightShift, 0x36, false),
        ["lwin"] = (VirtualKeys.LeftWin, 0x5B, true),
        ["esc"] = (VirtualKeys.Escape, 0x01, false),
        ["enter"] = (VirtualKeys.Return, 0x1C, false),
        ["tab"] = (0x09, 0x0F, false),
        ["space"] = (0x20, 0x39, false),
        ["m"] = (0x4D, ScanCodes.M, false),
        ["t"] = (0x54, ScanCodes.T, false),
        ["b"] = (0x42, ScanCodes.B, false),
        ["h"] = (0x48, ScanCodes.H, false),
        ["u"] = (0x55, 0x16, false),
        ["s"] = (0x53, 0x1F, false),
        ["a"] = (0x41, 0x1E, false),
        ["x"] = (0x58, 0x2D, false),
        ["r"] = (0x52, 0x13, false),
        ["g"] = (0x47, 0x22, false),
    };

    /// <summary>Feeds one event; returns "swallowed".</summary>
    private bool Key(string name, bool down, double dt = 0.03)
    {
        now += dt;
        scheduler.AdvanceTo(now - 10);
        var (vk, scan, ext) = Keys[name];
        return engine.Process(new RawKeyEvent(vk, scan, down, ext, IsInjected: false, ExtraInfo: 0, now));
    }

    private bool Down(string name, double dt = 0.03) => Key(name, true, dt);

    private bool Up(string name, double dt = 0.03) => Key(name, false, dt);

    private void Wait(double seconds)
    {
        now += seconds;
        scheduler.AdvanceTo(now - 10);
    }

    /// <summary>Presses a chord in order and releases it in reverse; returns every swallow decision.</summary>
    private List<bool> Chord(params string[] keys)
    {
        var result = keys.Select(k => Down(k)).ToList();
        result.AddRange(keys.Reverse().Select(k => Up(k)));
        return result;
    }

    private void AltGr(string letter, double holdBeforeLetter = 0.05)
    {
        Down("altgrctrl", 0.03);
        Down("ralt", 0.0);
        Wait(holdBeforeLetter);
        Assert.False(Down(letter));
        Assert.False(Up(letter));
        Up("altgrctrl");
        Up("ralt", 0.0);
    }

    [Fact]
    public void Right_Alt_held_one_second_starts_and_release_stops()
    {
        Assert.False(Down("ralt"));
        Wait(0.99);
        Assert.Empty(output.Kinds);
        Wait(0.02);
        Assert.Equal([GestureKind.DictationHoldStart], output.Kinds);
        Assert.False(Up("ralt"));
        Assert.Equal([GestureKind.DictationHoldStart, GestureKind.DictationHoldStop], output.Kinds);
    }

    [Fact]
    public void Right_Alt_tapped_twice_within_300ms_toggles_on_the_second_release()
    {
        Down("ralt"); Up("ralt");
        Down("ralt", 0.1);
        Assert.Empty(output.Kinds);
        Up("ralt");
        Assert.Equal([GestureKind.DictationToggle], output.Kinds);
        Wait(1.5);
        Assert.Equal([GestureKind.DictationToggle], output.Kinds);
    }

    [Theory]
    [InlineData("u")]
    [InlineData("m")]
    [InlineData("s")]
    public void AltGr_letters_type_and_start_nothing(string letter)
    {
        AltGr(letter);
        Wait(0.1);
        AltGr(letter);
        Wait(2);
        Assert.Empty(output.Kinds);
        Assert.Equal(0, output.Replays);
    }

    [Fact]
    public void AltGr_held_over_the_hold_delay_then_a_letter_aborts_the_dictation()
    {
        Down("altgrctrl");
        Down("ralt", 0);
        Wait(1.2);
        Assert.Equal([GestureKind.DictationHoldStart], output.Kinds);
        Assert.False(Down("u"));
        Assert.False(Up("u"));
        Up("altgrctrl");
        Up("ralt", 0);
        Assert.Equal([GestureKind.DictationHoldStart, GestureKind.DictationHoldAbort], output.Kinds);
    }

    [Fact]
    public void The_synthetic_AltGr_control_never_counts_as_Left_Ctrl()
    {
        // AltGr + M on de-DE must not look like Ctrl+Alt+M (Left Ctrl + Left Alt only).
        Down("altgrctrl"); Down("lalt", 0);
        Assert.False(Down("m"));
        Up("m"); Up("lalt"); Up("altgrctrl");
        Assert.Empty(output.Kinds);
    }

    [Fact]
    public void Right_Alt_sends_the_menu_mask_and_is_never_swallowed()
    {
        Assert.False(Down("ralt"));
        Assert.False(Up("ralt"));
        Assert.Equal(1, output.MenuMasks);
    }

    [Fact]
    public void Right_Shift_twice_toggles_translation_and_Shift_letter_does_not()
    {
        Down("rshift"); Up("rshift");
        Down("rshift", 0.1); Up("rshift");
        Assert.Equal([GestureKind.VoiceTranslationToggle], output.Kinds);

        Wait(1);
        Down("rshift"); Assert.False(Down("a")); Up("a"); Up("rshift");
        Down("rshift", 0.05); Assert.False(Down("a")); Up("a"); Up("rshift");
        Assert.Equal([GestureKind.VoiceTranslationToggle], output.Kinds);
    }

    [Fact]
    public void Left_Ctrl_Left_Alt_twice_translates_in_place_with_a_menu_mask()
    {
        Assert.All(Chord("lctrl", "lalt"), Assert.False);
        Wait(0.1);
        Assert.All(Chord("lctrl", "lalt"), Assert.False);
        Assert.Equal([GestureKind.TranslateInPlace], output.Kinds);
        Assert.True(output.MenuMasks >= 2);
    }

    [Fact]
    public void Right_Ctrl_with_Left_Alt_is_not_translate_in_place()
    {
        Chord("rctrl", "lalt"); Wait(0.1); Chord("rctrl", "lalt");
        Assert.Empty(output.Kinds);
    }

    [Fact]
    public void Ctrl_Shift_twice_fires_once_and_swallows_only_the_second_switch()
    {
        var first = Chord("lctrl", "lshift");
        Assert.All(first, Assert.False);
        Wait(0.1);
        var second = Chord("lctrl", "lshift");
        // Ctrl goes through; the Shift that completes the second tap is swallowed down and up.
        Assert.Equal([false, true, true, false], second);
        Assert.Equal([GestureKind.SwapSelectionLayout], output.Kinds);
    }

    [Fact]
    public void Ctrl_Shift_switch_is_not_swallowed_when_Windows_does_not_switch_on_it()
    {
        engine.Configure(new GestureEngineConfig { LayoutToggleIsCtrlShift = false });
        scheduler.Advance(0.5);
        Chord("lctrl", "lshift"); Wait(0.1);
        Assert.All(Chord("lctrl", "lshift"), Assert.False);
        Assert.Equal([GestureKind.SwapSelectionLayout], output.Kinds);
    }

    [Fact]
    public void A_key_under_a_held_back_Shift_replays_the_Shift_first()
    {
        // Ctrl+Shift, then quickly Ctrl+Shift+T (reopen tab): the app must see Ctrl+Shift+T, not Ctrl+T.
        Chord("lctrl", "lshift");
        Wait(0.1);
        Assert.False(Down("lctrl"));
        Assert.True(Down("lshift"));
        Assert.True(Down("t"));
        Assert.Equal(1, output.Replays);
        Assert.Equal([VirtualKeys.LeftShift, 0x54u], output.LastReplay.Select(k => k.VirtualKey));
        Assert.False(Up("t"));
        Assert.False(Up("lshift"));
        Assert.False(Up("lctrl"));
        Assert.Empty(output.Kinds);
    }

    [Fact]
    public void Ctrl_Alt_M_fires_meeting_and_swallows_the_M()
    {
        Down("lctrl"); Down("lalt");
        Assert.True(Down("m"));
        Assert.True(Up("m"));
        Up("lalt"); Up("lctrl");
        Assert.Equal([GestureKind.Meeting], output.Kinds);
    }

    [Fact]
    public void Ctrl_Alt_T_and_H_fire_and_B_only_while_a_meeting_records()
    {
        Down("lctrl"); Down("lalt");
        Assert.True(Down("t")); Up("t");
        Assert.True(Down("h")); Up("h");
        Assert.False(Down("b")); Up("b");
        engine.SetMeetingRecording(true);
        Assert.True(Down("b")); Up("b");
        Up("lalt"); Up("lctrl");
        Assert.Equal([GestureKind.TranslateSelectedText, GestureKind.HistoryPalette, GestureKind.AddChapter], output.Kinds);
    }

    [Fact]
    public void Esc_three_times_while_recording_cancels_and_every_Esc_passes()
    {
        engine.SetRecording(true);
        foreach (var _ in Enumerable.Range(0, 3))
        {
            Assert.False(Down("esc", 0.3));
            Assert.False(Up("esc"));
        }

        Assert.Equal([GestureKind.CancelProgress, GestureKind.CancelProgress, GestureKind.Cancel], output.Kinds);
        Assert.True(output.Gestures[^1].Flag);
    }

    // P7 B (spec 12 section 4.2, Q58): the full-screen reminder takes one Esc, also while a recording counts Esc ×3.
    [Fact]
    public void Armed_reminder_swallows_one_plain_Esc_and_it_does_not_count_toward_cancel()
    {
        engine.SetRecording(true);
        engine.ReminderEscapeArmed = true;

        Down("lctrl");
        Assert.False(Down("esc")); // Ctrl+Esc is not the dismiss.
        Up("esc");
        Up("lctrl");
        Wait(5); // Past the Esc ×3 window.
        output.Gestures.Clear();

        Assert.True(Down("esc", 0.3));
        Assert.True(Up("esc"));
        Assert.False(engine.ReminderEscapeArmed);
        Assert.Equal([GestureKind.ReminderDismiss], output.Kinds);

        foreach (var _ in Enumerable.Range(0, 3))
        {
            Assert.False(Down("esc", 0.3));
            Up("esc");
        }

        Assert.Equal([GestureKind.ReminderDismiss, GestureKind.CancelProgress, GestureKind.CancelProgress, GestureKind.Cancel], output.Kinds);
    }

    [Fact]
    public void Esc_when_not_recording_does_nothing()
    {
        foreach (var _ in Enumerable.Range(0, 3))
        {
            Assert.False(Down("esc", 0.3));
            Up("esc");
        }

        Assert.Empty(output.Kinds);
    }

    // Port of: ForceSubmitServiceTests (DidunyTests/ForceSubmitServiceTests.swift), on the hook engine: Windows has no
    // registrar, so "registered" means the chord is swallowed and posts ForceSubmit.
    [Fact]
    public void Force_submit_works_only_while_recording()
    {
        Down("lctrl");
        Assert.False(Down("enter")); Up("enter");
        engine.SetRecording(true);
        Assert.True(Down("enter"));
        Assert.True(Up("enter"));
        Up("lctrl");
        Assert.Equal([GestureKind.ForceSubmit], output.Kinds);

        engine.SetRecording(false);
        Down("lctrl", 0.5);
        Assert.False(Down("enter")); Up("enter");
        Up("lctrl");
        Assert.Equal([GestureKind.ForceSubmit], output.Kinds);
    }

    [Fact]
    public void Force_submit_switch_off_passes_the_keys()
    {
        engine.Configure(new GestureEngineConfig { ForceSubmitEnabled = false });
        engine.SetRecording(true);
        Assert.All(Chord("lctrl", "enter"), Assert.False);
        Assert.Empty(output.Kinds);
    }

    [Fact]
    public void Force_submit_count_one_triggers_on_the_first_press()
    {
        engine.SetRecording(true);
        Chord("lctrl", "enter");
        Assert.Equal([GestureKind.ForceSubmit], output.Kinds);
    }

    [Fact]
    public void Force_submit_count_two_needs_two_presses_close_together()
    {
        engine.Configure(new GestureEngineConfig { ForceSubmitPressCount = 2 });
        engine.SetRecording(true);
        Chord("lctrl", "enter");
        Assert.Empty(output.Kinds);
        Wait(0.1);
        Chord("lctrl", "enter");
        Assert.Equal([GestureKind.ForceSubmit], output.Kinds);
    }

    [Fact]
    public void Force_submit_presses_too_far_apart_do_not_trigger_count_two()
    {
        engine.Configure(new GestureEngineConfig { ForceSubmitPressCount = 2 });
        engine.SetRecording(true);
        Chord("lctrl", "enter");
        Wait(0.4);
        Chord("lctrl", "enter");
        Assert.Empty(output.Kinds);
    }

    [Fact]
    public void Force_submit_is_off_while_a_shortcut_is_being_recorded_and_live_after()
    {
        session.Begin();
        engine.SetRecording(true);
        Assert.All(Chord("lctrl", "enter"), Assert.False);
        Assert.Empty(output.Kinds);

        session.End();
        Wait(0.5);
        Chord("lctrl", "enter");
        Assert.Equal([GestureKind.ForceSubmit], output.Kinds);
    }

    [Fact]
    public void Force_submit_takes_its_recorded_chord()
    {
        engine.Configure(new GestureEngineConfig
        {
            ForceSubmitKeys = new ShortcutKeys.Chord(ModifierFamilies.Ctrl | ModifierFamilies.Shift, 0x1C, false, 0x0D),
        });
        engine.SetRecording(true);
        Chord("lctrl", "enter");
        Assert.Empty(output.Kinds);
        Wait(0.5);
        Chord("lctrl", "lshift", "enter");
        Assert.Equal([GestureKind.ForceSubmit], output.Kinds);
    }

    [Fact]
    public void Additional_shortcuts_toggle_dictation_and_translation()
    {
        engine.Configure(new GestureEngineConfig
        {
            ToggleRecordingKeys = new ShortcutKeys.Chord(ModifierFamilies.Ctrl | ModifierFamilies.Alt, 0x13, false, 0x52),
            ToggleTranslationKeys = new ShortcutKeys.Chord(ModifierFamilies.Ctrl | ModifierFamilies.Alt, 0x1F, false, 0x53),
        });
        Wait(0.5);
        Chord("lctrl", "lalt", "r");
        Wait(0.5);
        Chord("lctrl", "lalt", "s");
        Assert.Equal([GestureKind.DictationToggle, GestureKind.VoiceTranslationToggle], output.Kinds);
    }

    [Fact]
    public void A_recorded_Translate_meeting_shortcut_fires_and_a_Translate_meeting_keeps_Ctrl_Alt_B_for_the_front_app()
    {
        // P6 S2: Translate meeting has no default key (Q41); here Ctrl+Alt+Shift+M is recorded.
        engine.Configure(new GestureEngineConfig
        {
            MeetingTranslationKeys = new ShortcutKeys.Chord(ModifierFamilies.Ctrl | ModifierFamilies.Alt | ModifierFamilies.Shift, 0x32, false, 0x4D),
        });
        Wait(0.5);
        Chord("lctrl", "lalt", "lshift", "m");
        engine.SetChapterSuppressed(true);
        engine.SetMeetingRecording(true);
        Down("lctrl"); Down("lalt");
        Assert.False(Down("b")); Up("b");
        Up("lalt"); Up("lctrl");
        Assert.Equal([GestureKind.MeetingTranslation], output.Kinds);
    }

    public static TheoryData<string[]> SystemShortcuts => new()
    {
        { new[] { "lwin", "x" } },
        { new[] { "lwin", "space" } },
        { new[] { "lwin", "h" } },
        { new[] { "lwin", "lalt", "r" } },
        { new[] { "lwin", "lalt", "g" } },
        { new[] { "lalt", "tab" } },
        { new[] { "lalt", "lshift" } },
        { new[] { "lctrl", "lshift" } },
        { new[] { "lctrl", "lalt", "x" } },
        { new[] { "lctrl", "lshift", "esc" } },
    };

    [Theory]
    [MemberData(nameof(SystemShortcuts))]
    public void System_shortcuts_are_never_swallowed(string[] keys)
    {
        // Pressed twice, quickly, to also cover double-tap state.
        Assert.All(Chord(keys), Assert.False);
        Wait(1);
        Assert.All(Chord(keys), Assert.False);
    }

    [Fact]
    public void Diduny_own_injected_keys_are_ignored()
    {
        var marked = new RawKeyEvent(0x41, 0x1E, true, false, IsInjected: true, SyntheticMarker.Extra, now);
        Down("ralt");
        Assert.False(engine.Process(marked));
        Wait(1.1);
        Assert.Equal([GestureKind.DictationHoldStart], output.Kinds);
    }

    [Fact]
    public void Gestures_are_off_while_a_shortcut_is_recorded_but_releases_land()
    {
        Down("ralt");
        session.Begin();
        Wait(1.2);
        Up("ralt");
        Chord("lctrl", "lalt"); Chord("lctrl", "lalt");
        Down("lctrl"); Down("lalt");
        Assert.False(Down("m"));
        Up("m"); Up("lalt"); Up("lctrl");
        session.End();
        Assert.Empty(output.Kinds);
    }

    [Fact]
    public void Auto_repeat_of_a_held_key_is_not_a_new_press()
    {
        Down("ralt");
        for (var i = 0; i < 40; i++) // 1.2 s of auto-repeat
        {
            Assert.False(Down("ralt", 0.03));
        }

        Up("ralt");
        Assert.Equal([GestureKind.DictationHoldStart, GestureKind.DictationHoldStop], output.Kinds);
        Assert.Equal(1, output.MenuMasks);
    }

    private sealed class Output : IGestureOutput
    {
        public List<GestureEvent> Gestures { get; } = [];

        public List<GestureKind> Kinds => [.. Gestures.Select(g => g.Kind)];

        public int MenuMasks { get; private set; }

        public int Replays { get; private set; }

        public IReadOnlyList<RawKeyEvent> LastReplay { get; private set; } = [];

        public void Post(GestureEvent gesture) => Gestures.Add(gesture);

        public void SendMenuMask() => MenuMasks++;

        public void Replay(IReadOnlyList<RawKeyEvent> keys)
        {
            Replays++;
            LastReplay = keys;
        }
    }
}
