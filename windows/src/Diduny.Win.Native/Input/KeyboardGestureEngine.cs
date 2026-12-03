using Diduny.Win.Core.Gestures;
using Diduny.Win.Core.Logging;
using Diduny.Win.Core.Time;

namespace Diduny.Win.Native.Input;

/// <summary>Settings the engine reads. Changed only on the hook thread (KeyboardHook.Invoke).</summary>
public sealed record GestureEngineConfig
{
    public Core.Settings.PushToTalkConfigurator.Config Dictation { get; init; } = new(ModifierKey.RightAlt, true, true, 2, 1.0);

    public Core.Settings.PushToTalkConfigurator.Config VoiceTranslation { get; init; } = new(ModifierKey.RightShift, false, true, 2, 1.0);

    public bool TranslateInPlaceEnabled { get; init; } = true;

    public int TranslateInPlacePressCount { get; init; } = 2;

    public bool ConvertEnabled { get; init; } = true;

    public int ConvertPressCount { get; init; } = 2;

    /// <summary>Windows switches layouts on Ctrl+Shift (HKCU\Keyboard Layout\Toggle).</summary>
    public bool LayoutToggleIsCtrlShift { get; init; }

    public bool EscapeCancelEnabled { get; init; } = true;

    public int EscapeCancelPressCount { get; init; } = 3;

    public bool EscapeCancelSaveAudio { get; init; } = true;

    public bool MeetingEnabled { get; init; } = true;

    public bool TranslateSelectedTextEnabled { get; init; } = true;

    public bool AddChapterEnabled { get; init; } = true;

    public bool HistoryPaletteEnabled { get; init; } = true;

    public bool ForceSubmitEnabled { get; init; } = true;
}

/// <summary>
/// The decisions of the one WH_KEYBOARD_LL hook (spec 01 section 3.2, spec 02 section 3.1, shared/shortcuts.json rules).
/// <see cref="Process"/> runs inside the hook callback: it reads and updates in-memory state only, decides whether
/// to swallow the key, and queues all other work through <see cref="IGestureOutput"/>. No I/O, no locks, no waits.
/// The scheduler must run its work on the hook thread too, so all state stays on one thread.
/// </summary>
public sealed class KeyboardGestureEngine
{
    private readonly IGestureOutput output;
    private readonly ShortcutCaptureSession captureSession;
    private readonly PushToTalkGesture dictation;
    private readonly PushToTalkGesture voiceTranslation;
    private readonly EscapeCancelCounter escape;
    private readonly bool[] down = new bool[256];
    private readonly bool[] swallowedUntilUp = new bool[256];

    private ModifierTapGesture translateInPlace;
    private ModifierTapGesture convert;
    private PressCounter chordCounter;
    private GestureKind? lastChord;
    private GestureEngineConfig config = new();
    private volatile bool isRecording;
    private volatile bool isMeetingRecording;

    /// <summary>Modifier key-downs of a Ctrl+Shift tap that were swallowed to stop the second layout switch.</summary>
    private readonly List<RawKeyEvent> heldBackModifiers = [];

    public KeyboardGestureEngine(IDelayScheduler scheduler, ShortcutCaptureSession captureSession, IGestureOutput output)
    {
        this.output = output;
        this.captureSession = captureSession;
        dictation = new PushToTalkGesture(scheduler, captureSession, "dictation")
        {
            OnKeyDown = () => output.Post(new GestureEvent(GestureKind.DictationHoldStart)),
            OnKeyUp = () => output.Post(new GestureEvent(GestureKind.DictationHoldStop)),
            OnHoldAborted = () => output.Post(new GestureEvent(GestureKind.DictationHoldAbort)),
            OnToggle = () => output.Post(new GestureEvent(GestureKind.DictationToggle)),
        };
        voiceTranslation = new PushToTalkGesture(scheduler, captureSession, "voiceTranslation")
        {
            OnToggle = () => output.Post(new GestureEvent(GestureKind.VoiceTranslationToggle)),
        };
        dictation.ConvertPair = ConvertPair;
        voiceTranslation.ConvertPair = ConvertPair;
        escape = new EscapeCancelCounter(scheduler, captureSession)
        {
            OnProgress = (n, of) => output.Post(new GestureEvent(GestureKind.CancelProgress, n, of)),
            OnCancel = keep => output.Post(new GestureEvent(GestureKind.Cancel, Flag: keep)),
        };
        Configure(config);
    }

    public PushToTalkGesture Dictation => dictation;

    public PushToTalkGesture VoiceTranslation => voiceTranslation;

    /// <summary>Apply settings. Call on the hook thread.</summary>
    public void Configure(GestureEngineConfig newConfig)
    {
        config = newConfig;
        Core.Settings.PushToTalkConfigurator.Apply(config.Dictation, dictation);
        Core.Settings.PushToTalkConfigurator.Apply(config.VoiceTranslation, voiceTranslation);
        translateInPlace = new ModifierTapGesture(ModifierTapGesture.DefaultThreshold, ModifierTapGesture.Modifiers.CtrlAlt, config.TranslateInPlacePressCount);
        convert = new ModifierTapGesture(ModifierTapGesture.ConvertThreshold, ModifierTapGesture.Modifiers.CtrlShift, config.ConvertPressCount);
        escape.Enabled = config.EscapeCancelEnabled;
        escape.RequiredPressCount = config.EscapeCancelPressCount;
        escape.SaveAudio = config.EscapeCancelSaveAudio;
    }

    /// <summary>A dictation or voice translation records: Esc ×3 and Ctrl+Enter are armed. Call on the hook thread.</summary>
    public void SetRecording(bool recording)
    {
        isRecording = recording;
        if (recording)
        {
            escape.Activate();
        }
        else
        {
            escape.Deactivate();
        }
    }

    /// <summary>A meeting records: Ctrl+Alt+B is armed. Call on the hook thread.</summary>
    public void SetMeetingRecording(bool recording) => isMeetingRecording = recording;

    /// <summary>External cancel or silence stop (Mac resetHandsFreeMode). Call on the hook thread.</summary>
    public void ResetHandsFreeMode()
    {
        dictation.ResetHandsFreeMode();
        voiceTranslation.ResetHandsFreeMode();
    }

    /// <summary>Returns true to swallow the key.</summary>
    public bool Process(RawKeyEvent e)
    {
        // Our own SendInput: pass, and never let it count as "another key".
        if (e.IsInjected && e.ExtraInfo == SyntheticMarker.Extra)
        {
            return false;
        }

        // The synthetic Left Ctrl of AltGr: pass it on, hide it from every gesture and chord.
        if (e.VirtualKey == VirtualKeys.LeftControl && (e.ScanCode & 0x200) != 0)
        {
            return false;
        }

        var vk = Normalize(e);
        if (vk > 0xFF)
        {
            return false;
        }

        if (!e.IsDown)
        {
            return ProcessUp(vk, e);
        }

        var isRepeat = down[vk];
        down[vk] = true;

        if (swallowedUntilUp[vk])
        {
            return true;
        }

        if (IsModifier(vk))
        {
            return isRepeat ? false : ProcessModifierDown(vk, e);
        }

        return ProcessOtherKeyDown(vk, e, isRepeat);
    }

    private bool ProcessUp(uint vk, RawKeyEvent e)
    {
        down[vk] = false;
        var swallow = swallowedUntilUp[vk];
        swallowedUntilUp[vk] = false;

        if (IsModifier(vk))
        {
            heldBackModifiers.RemoveAll(k => Normalize(k) == vk);
            ModifierChanged(vk, isDown: false, e.Time);
        }

        return swallow;
    }

    private bool ProcessModifierDown(uint vk, RawKeyEvent e)
    {
        ModifierChanged(vk, isDown: true, e.Time);

        var swallow = false;

        // Ctrl+Shift layout switch: let the first tap switch, swallow the completing key of later taps,
        // so the layout moves at most one step (spec 02 section 1.C, P0 check).
        if (config.ConvertEnabled && config.LayoutToggleIsCtrlShift && !captureSession.IsActive
            && convert.ChordDownPress >= 2 && (Family(vk) is ModifierFamilies.Ctrl or ModifierFamilies.Shift))
        {
            swallow = true;
            swallowedUntilUp[vk] = true;
            heldBackModifiers.Add(e);
        }

        // Menu mask: a tracked Alt went down (spec 01 sections 1.1 and 3.2, DECISIONS parity rules).
        var dictationKeyIsThisAlt = Family(vk) == ModifierFamilies.Alt && KeyFor(vk) == config.Dictation.Key && dictation.IsMonitoring;
        var ctrlAltChord = down[VirtualKeys.LeftControl] && down[VirtualKeys.LeftMenu] && (vk == VirtualKeys.LeftMenu || vk == VirtualKeys.LeftControl);
        if (!captureSession.IsActive && (dictationKeyIsThisAlt || (ctrlAltChord && config.TranslateInPlaceEnabled)))
        {
            output.SendMenuMask();
        }

        return swallow;
    }

    private void ModifierChanged(uint vk, bool isDown, double time)
    {
        var key = KeyFor(vk);
        var families = FamiliesDown();
        dictation.HandleKey(key, isDown, time, families);
        voiceTranslation.HandleKey(key, isDown, time, families);

        if (captureSession.IsActive)
        {
            translateInPlace.Reset();
            convert.Reset();
            return;
        }

        if (config.TranslateInPlaceEnabled && translateInPlace.ModifiersChanged(InplaceModifiers(), time))
        {
            output.Post(new GestureEvent(GestureKind.TranslateInPlace));
        }

        if (config.ConvertEnabled && convert.ModifiersChanged(ConvertModifiers(), time))
        {
            output.Post(new GestureEvent(GestureKind.SwapSelectionLayout));
        }
    }

    private bool ProcessOtherKeyDown(uint vk, RawKeyEvent e, bool isRepeat)
    {
        dictation.OtherKeyDown();
        voiceTranslation.OtherKeyDown();
        translateInPlace.KeyDown();
        convert.KeyDown();

        var swallow = false;

        // A key under a held-back Ctrl/Shift (for example Ctrl+Shift+T after a quick tap): give the app the
        // modifier back first, so the app sees the chord the user typed.
        if (heldBackModifiers.Count > 0)
        {
            var replay = new List<RawKeyEvent>(heldBackModifiers) { e };
            foreach (var held in heldBackModifiers)
            {
                swallowedUntilUp[Normalize(held)] = false;
            }

            heldBackModifiers.Clear();
            output.Replay(replay);
            swallow = true;
        }

        if (captureSession.IsActive)
        {
            return swallow;
        }

        if (vk == VirtualKeys.Escape)
        {
            // Observed, never swallowed.
            if (!isRepeat)
            {
                escape.HandleEscape(e.Time);
            }

            return swallow;
        }

        if (vk == VirtualKeys.Return && isRecording && config.ForceSubmitEnabled && CtrlOnly())
        {
            swallowedUntilUp[vk] = true;
            if (!isRepeat)
            {
                output.Post(new GestureEvent(GestureKind.ForceSubmit));
            }

            return true;
        }

        if (MatchChord(e.ScanCode) is GestureKind chord)
        {
            swallowedUntilUp[vk] = true;
            if (!isRepeat)
            {
                if (lastChord != chord)
                {
                    chordCounter.Reset();
                }

                lastChord = chord;
                if (chordCounter.Register(e.Time, required: 1))
                {
                    output.Post(new GestureEvent(chord));
                }
            }

            return true;
        }

        return swallow;
    }

    /// <summary>Ctrl+Alt+letter chords: physical Left Ctrl + Left Alt only, so AltGr+letter still types.</summary>
    private GestureKind? MatchChord(uint scanCode)
    {
        if (!down[VirtualKeys.LeftControl] || !down[VirtualKeys.LeftMenu]
            || down[VirtualKeys.RightControl] || down[VirtualKeys.RightMenu]
            || down[VirtualKeys.LeftShift] || down[VirtualKeys.RightShift]
            || down[VirtualKeys.LeftWin] || down[VirtualKeys.RightWin])
        {
            return null;
        }

        return scanCode switch
        {
            ScanCodes.M when config.MeetingEnabled => GestureKind.Meeting,
            ScanCodes.T when config.TranslateSelectedTextEnabled => GestureKind.TranslateSelectedText,
            ScanCodes.H when config.HistoryPaletteEnabled => GestureKind.HistoryPalette,
            ScanCodes.B when config.AddChapterEnabled && isMeetingRecording => GestureKind.AddChapter,
            _ => null,
        };
    }

    private bool CtrlOnly() =>
        (down[VirtualKeys.LeftControl] || down[VirtualKeys.RightControl])
        && !down[VirtualKeys.LeftMenu] && !down[VirtualKeys.RightMenu]
        && !down[VirtualKeys.LeftShift] && !down[VirtualKeys.RightShift]
        && !down[VirtualKeys.LeftWin] && !down[VirtualKeys.RightWin];

    private ModifierFamilies? ConvertPair() => config.ConvertEnabled ? ModifierFamilies.Ctrl | ModifierFamilies.Shift : null;

    private ModifierFamilies FamiliesDown()
    {
        var f = ModifierFamilies.None;
        if (down[VirtualKeys.LeftControl] || down[VirtualKeys.RightControl])
        {
            f |= ModifierFamilies.Ctrl;
        }

        if (down[VirtualKeys.LeftMenu] || down[VirtualKeys.RightMenu])
        {
            f |= ModifierFamilies.Alt;
        }

        if (down[VirtualKeys.LeftShift] || down[VirtualKeys.RightShift])
        {
            f |= ModifierFamilies.Shift;
        }

        if (down[VirtualKeys.LeftWin] || down[VirtualKeys.RightWin])
        {
            f |= ModifierFamilies.Win;
        }

        return f;
    }

    // Port of: InplaceTranslationHotkeyMonitor.modifiers(from:reserved:chord:) for Left Ctrl + Left Alt.
    // Keys push-to-talk owns are "other". Right Ctrl and Right Alt (AltGr) are not part of the chord.
    private ModifierTapGesture.Modifiers InplaceModifiers()
    {
        var m = ModifierTapGesture.Modifiers.None;
        foreach (var reserved in new[] { config.Dictation, config.VoiceTranslation })
        {
            if (reserved.ShouldMonitor && reserved.Key != ModifierKey.None && down[VkFor(reserved.Key)])
            {
                m |= ModifierTapGesture.Modifiers.Other;
            }
        }

        if (down[VirtualKeys.LeftControl])
        {
            m |= ModifierTapGesture.Modifiers.Ctrl;
        }

        if (down[VirtualKeys.LeftMenu])
        {
            m |= ModifierTapGesture.Modifiers.Alt;
        }

        if (down[VirtualKeys.RightControl] || down[VirtualKeys.RightMenu] || down[VirtualKeys.LeftShift]
            || down[VirtualKeys.RightShift] || down[VirtualKeys.LeftWin] || down[VirtualKeys.RightWin])
        {
            m |= ModifierTapGesture.Modifiers.Other;
        }

        return m;
    }

    // Port of: TypingConvertMonitor modifiers. Left and right keys both count.
    private ModifierTapGesture.Modifiers ConvertModifiers()
    {
        var f = FamiliesDown();
        var m = ModifierTapGesture.Modifiers.None;
        if (f.HasFlag(ModifierFamilies.Ctrl))
        {
            m |= ModifierTapGesture.Modifiers.Ctrl;
        }

        if (f.HasFlag(ModifierFamilies.Shift))
        {
            m |= ModifierTapGesture.Modifiers.Shift;
        }

        if (f.HasFlag(ModifierFamilies.Alt) || f.HasFlag(ModifierFamilies.Win))
        {
            m |= ModifierTapGesture.Modifiers.Other;
        }

        return m;
    }

    /// <summary>Generic VK_SHIFT/VK_CONTROL/VK_MENU (rare in LL hooks) become their side-specific key.</summary>
    internal static uint Normalize(RawKeyEvent e) => e.VirtualKey switch
    {
        VirtualKeys.Shift => e.ScanCode == 0x36 ? VirtualKeys.RightShift : VirtualKeys.LeftShift,
        VirtualKeys.Control => e.IsExtended ? VirtualKeys.RightControl : VirtualKeys.LeftControl,
        VirtualKeys.Menu => e.IsExtended ? VirtualKeys.RightMenu : VirtualKeys.LeftMenu,
        _ => e.VirtualKey,
    };

    private static bool IsModifier(uint vk) => vk is >= VirtualKeys.LeftShift and <= VirtualKeys.RightMenu
        or VirtualKeys.LeftWin or VirtualKeys.RightWin;

    private static ModifierFamilies Family(uint vk) => KeyFor(vk).Family();

    internal static ModifierKey KeyFor(uint vk) => vk switch
    {
        VirtualKeys.LeftShift => ModifierKey.LeftShift,
        VirtualKeys.RightShift => ModifierKey.RightShift,
        VirtualKeys.LeftControl => ModifierKey.LeftCtrl,
        VirtualKeys.RightControl => ModifierKey.RightCtrl,
        VirtualKeys.LeftMenu => ModifierKey.LeftAlt,
        VirtualKeys.RightMenu => ModifierKey.RightAlt,
        VirtualKeys.LeftWin => ModifierKey.LeftWin,
        VirtualKeys.RightWin => ModifierKey.RightWin,
        _ => ModifierKey.None,
    };

    internal static uint VkFor(ModifierKey key) => key switch
    {
        ModifierKey.LeftShift => VirtualKeys.LeftShift,
        ModifierKey.RightShift => VirtualKeys.RightShift,
        ModifierKey.LeftCtrl => VirtualKeys.LeftControl,
        ModifierKey.RightCtrl => VirtualKeys.RightControl,
        ModifierKey.LeftAlt => VirtualKeys.LeftMenu,
        ModifierKey.RightAlt => VirtualKeys.RightMenu,
        ModifierKey.LeftWin => VirtualKeys.LeftWin,
        ModifierKey.RightWin => VirtualKeys.RightWin,
        _ => 0,
    };

    internal void LogState() => Log.Input.Debug($"engine recording={isRecording} meeting={isMeetingRecording}");
}
