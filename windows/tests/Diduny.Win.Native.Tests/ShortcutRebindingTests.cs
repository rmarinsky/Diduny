using Diduny.Win.Core.Gestures;
using Diduny.Win.Core.Settings;
using Diduny.Win.Core.Shortcuts;
using Diduny.Win.Core.Tests.TestSupport;
using Diduny.Win.Native.Input;

namespace Diduny.Win.Native.Tests;

/// <summary>
/// P2 exit checks on the engine: a rebind works at once, the recorder captures through the hook, and a pass-through app
/// gets every key while no gesture fires.
/// </summary>
public sealed class ShortcutRebindingTests : IDisposable
{
    private static readonly Dictionary<string, (uint Vk, uint Scan, bool Ext)> Keys = new()
    {
        ["ralt"] = (VirtualKeys.RightMenu, 0x38, true),
        ["lalt"] = (VirtualKeys.LeftMenu, 0x38, false),
        ["lctrl"] = (VirtualKeys.LeftControl, 0x1D, false),
        ["rctrl"] = (VirtualKeys.RightControl, 0x1D, true),
        ["lshift"] = (VirtualKeys.LeftShift, 0x2A, false),
        ["esc"] = (VirtualKeys.Escape, 0x01, false),
        ["f8"] = (0x77, 0x42, false),
        ["t"] = (0x54, 0x14, false),
        ["y"] = (0x59, 0x15, false),
    };

    private readonly ManualScheduler scheduler = new();
    private readonly ShortcutCaptureSession session = new();
    private readonly Output output = new();
    private readonly KeyboardGestureEngine engine;
    private readonly string dir = Path.Combine(Path.GetTempPath(), "diduny-rebind-" + Guid.NewGuid().ToString("N"));
    private readonly List<CaptureOutput> captured = [];
    private double now = 10;

    public ShortcutRebindingTests()
    {
        engine = new KeyboardGestureEngine(scheduler, session, output);
        Wait(0.5); // start cooldown
    }

    public void Dispose()
    {
        if (Directory.Exists(dir))
        {
            Directory.Delete(dir, recursive: true);
        }
    }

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

    private List<bool> Chord(params string[] keys)
    {
        var result = keys.Select(k => Down(k)).ToList();
        result.AddRange(keys.Reverse().Select(k => Up(k)));
        return result;
    }

    private void Tap(string key, int times)
    {
        for (var i = 0; i < times; i++)
        {
            Down(key, 0.05);
            Up(key);
        }
    }

    private void Reconfigure(GestureEngineConfig config)
    {
        engine.Configure(config);
        Wait(0.5); // a changed push-to-talk key restarts its gesture with the start cooldown
    }

    [Fact]
    public void A_new_dictation_key_works_at_once_and_the_old_one_stops()
    {
        Reconfigure(new GestureEngineConfig { Dictation = new(ModifierKey.RightCtrl, true, true, 2, 1.0) });

        Tap("ralt", 2);
        Assert.Empty(output.Kinds);
        Tap("rctrl", 2);
        Assert.Equal([GestureKind.DictationToggle], output.Kinds);
    }

    [Fact]
    public void An_unrelated_change_does_not_break_a_running_hold()
    {
        Down("ralt");
        Wait(1.1);
        Assert.Equal([GestureKind.DictationHoldStart], output.Kinds);
        engine.Configure(new GestureEngineConfig { TranslateSelectedTextEnabled = false });
        Up("ralt");
        Assert.Equal([GestureKind.DictationHoldStart, GestureKind.DictationHoldStop], output.Kinds);
    }

    [Fact]
    public void A_new_chord_fires_and_the_old_chord_passes()
    {
        var ctrlShiftY = new ShortcutKeys.Chord(ModifierFamilies.Ctrl | ModifierFamilies.Shift, 0x15, false, 0x59);
        Reconfigure(new GestureEngineConfig { TranslateSelectedTextKeys = ctrlShiftY, ConvertEnabled = false });

        Assert.All(Chord("lctrl", "lalt", "t"), Assert.False);
        Assert.Empty(output.Kinds);
        Assert.Equal([false, false, true, true, false, false], Chord("lctrl", "lshift", "y"));
        Assert.Equal([GestureKind.TranslateSelectedText], output.Kinds);
    }

    [Fact]
    public void A_chord_set_to_two_presses_fires_on_the_second()
    {
        Reconfigure(new GestureEngineConfig { TranslateSelectedTextPressCount = 2 });
        Down("lctrl");
        Down("lalt");
        Assert.True(Down("t"));
        Up("t");
        Assert.Empty(output.Kinds);
        Assert.True(Down("t", 0.1));
        Up("t");
        Assert.Equal([GestureKind.TranslateSelectedText], output.Kinds);
    }

    [Fact]
    public void A_new_pair_drives_translate_in_place()
    {
        Reconfigure(new GestureEngineConfig { TranslateInPlaceModifiers = ModifierFamilies.Ctrl | ModifierFamilies.Shift, ConvertEnabled = false });
        Chord("lctrl", "lalt");
        Chord("lctrl", "lalt");
        Assert.Empty(output.Kinds);
        Chord("lctrl", "lshift");
        Chord("lctrl", "lshift");
        Assert.Equal([GestureKind.TranslateInPlace], output.Kinds);
    }

    [Fact]
    public void A_new_cancel_key_counts_and_Esc_no_longer_does()
    {
        Reconfigure(new GestureEngineConfig { CancelKey = new ShortcutKeys.Chord(ModifierFamilies.None, 0x42, false, 0x77) });
        engine.SetRecording(true);
        Tap("esc", 3);
        Assert.DoesNotContain(GestureKind.Cancel, output.Kinds);
        Tap("f8", 3);
        Assert.Contains(GestureKind.Cancel, output.Kinds);
    }

    [Fact]
    public void In_a_pass_through_app_every_key_passes_and_nothing_fires()
    {
        engine.PassThrough = true;
        Assert.All(Chord("lctrl", "lalt", "t"), Assert.False);
        Tap("ralt", 2);
        Chord("lctrl", "lalt");
        Chord("lctrl", "lalt");
        Assert.Empty(output.Kinds);
        Assert.Equal(0, output.MenuMasks);

        engine.PassThrough = false;
        Wait(0.5);
        Assert.Equal([false, false, true, true, false, false], Chord("lctrl", "lalt", "t"));
        Assert.Equal([GestureKind.TranslateSelectedText], output.Kinds);
    }

    [Fact]
    public void Entering_a_pass_through_app_during_a_hold_stops_the_recording()
    {
        Down("ralt");
        Wait(1.1);
        engine.PassThrough = true;
        Up("ralt");
        Assert.Equal([GestureKind.DictationHoldStart, GestureKind.DictationHoldStop], output.Kinds);
    }

    [Fact]
    public void The_recorder_captures_a_chord_through_the_hook_and_swallows_its_key()
    {
        engine.BeginCapture(ShortcutKind.KeyChord, captured.Add);
        Assert.True(session.IsActive);
        Assert.False(Down("lctrl"));
        Assert.False(Down("lalt"));
        Assert.True(Down("t"));
        Assert.True(Up("t"));
        Up("lalt");
        Up("lctrl");

        Assert.Empty(output.Kinds);
        Assert.False(session.IsActive);
        Assert.Equal([new CaptureOutput.Commit(new ShortcutKeys.Chord(ModifierFamilies.Ctrl | ModifierFamilies.Alt, 0x14, false, 0x54))], captured);
    }

    [Fact]
    public void The_recorder_captures_a_lone_modifier_and_masks_Alt()
    {
        engine.BeginCapture(ShortcutKind.ModifierKey, captured.Add);
        Assert.False(Down("ralt"));
        Assert.False(Up("ralt"));
        Assert.Equal([new CaptureOutput.Commit(new ShortcutKeys.Modifier(ModifierKey.RightAlt))], captured);
        Assert.Equal(1, output.MenuMasks);
        Assert.Empty(output.Kinds);
    }

    [Fact]
    public void A_rejected_key_keeps_recording_and_cancel_aborts()
    {
        engine.BeginCapture(ShortcutKind.ModifierKey, captured.Add);
        Assert.True(Down("t"));
        Up("t");
        engine.CancelCapture();
        Assert.Equal([new CaptureOutput.Reject(CaptureRejection.ModifiersOnly), CaptureOutput.Abort], captured);
        Assert.False(session.IsActive);
    }

    [Fact]
    public void The_config_follows_the_stored_settings()
    {
        var settings = SettingsStore.Load(Path.Combine(dir, "settings.json"));
        settings.TrySetShortcutKeys(ShortcutAction.Dictation, new ShortcutKeys.Modifier(ModifierKey.RightShift));
        settings.TrySetShortcutKeys(ShortcutAction.VoiceTranslation, new ShortcutKeys.Modifier(ModifierKey.RightCtrl));
        settings.TrySetShortcutKeys(ShortcutAction.Dictation, new ShortcutKeys.Modifier(ModifierKey.RightShift));
        settings.SetShortcutEnabled(ShortcutAction.TranslateInPlace, false);
        settings.SetShortcutPressCount(ShortcutAction.SwapSelectionLayout, 3);

        var config = GestureEngineConfig.From(settings, layoutToggleIsCtrlShift: true);

        Assert.Equal(ModifierKey.RightShift, config.Dictation.Key);
        Assert.False(config.Dictation.Hold); // a Shift key never holds
        Assert.Equal(ModifierKey.RightCtrl, config.VoiceTranslation.Key);
        Assert.False(config.TranslateInPlaceEnabled);
        Assert.Equal(ModifierFamilies.Ctrl | ModifierFamilies.Alt, config.TranslateInPlaceModifiers);
        Assert.Equal(3, config.ConvertPressCount);
        Assert.True(config.LayoutToggleIsCtrlShift);
        Assert.Equal(new GestureEngineConfig { LayoutToggleIsCtrlShift = true, Dictation = config.Dictation, VoiceTranslation = config.VoiceTranslation, TranslateInPlaceEnabled = false, ConvertPressCount = 3 }, config);
    }

    private sealed class Output : IGestureOutput
    {
        public List<GestureEvent> Gestures { get; } = [];

        public List<GestureKind> Kinds => [.. Gestures.Select(g => g.Kind)];

        public int MenuMasks { get; private set; }

        public void Post(GestureEvent gesture) => Gestures.Add(gesture);

        public void SendMenuMask() => MenuMasks++;

        public void Replay(IReadOnlyList<RawKeyEvent> keys)
        {
        }
    }
}
