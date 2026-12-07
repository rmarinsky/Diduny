using Diduny.Win.Core.Gestures;
using Diduny.Win.Core.Logging;
using Diduny.Win.Core.Shortcuts;
using Diduny.Win.Core.Time;

namespace Diduny.Win.Native.Input;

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

    // P6 S2: a Translate meeting records: Esc ×3 is armed, Ctrl+Alt+B is not (no chapters).
    private volatile bool isChapterSuppressed;
    private volatile bool passThrough;
    private volatile bool reminderEscapeArmed; // P7 B
    private bool wasPassThrough;
    private ShortcutCaptureMachine? capture;
    private Action<CaptureOutput>? captureOutput;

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
        ApplyPushToTalk(config);
        Configure(config);
    }

    public PushToTalkGesture Dictation => dictation;

    public PushToTalkGesture VoiceTranslation => voiceTranslation;

    /// <summary>Apply settings. Call on the hook thread.</summary>
    /// <summary>
    /// Apply settings; a rebind works at once. Call on the hook thread. The push-to-talk gestures restart only when
    /// their own settings changed, so another change does not end a hands-free recording.
    /// </summary>
    public void Configure(GestureEngineConfig newConfig)
    {
        ArgumentNullException.ThrowIfNull(newConfig);
        var old = config;
        config = newConfig;
        if (old.Dictation != newConfig.Dictation || old.VoiceTranslation != newConfig.VoiceTranslation)
        {
            ApplyPushToTalk(newConfig);
        }

        translateInPlace = new ModifierTapGesture(ModifierTapGesture.DefaultThreshold, ToModifiers(config.TranslateInPlaceModifiers), config.TranslateInPlacePressCount);
        convert = new ModifierTapGesture(ModifierTapGesture.ConvertThreshold, ToModifiers(config.ConvertModifiers), config.ConvertPressCount);
        chordCounter.Reset();
        escape.Enabled = config.EscapeCancelEnabled;
        escape.RequiredPressCount = config.EscapeCancelPressCount;
        escape.SaveAudio = config.EscapeCancelSaveAudio;
        Log.Input.Info($"gesture engine configured");
    }

    /// <summary>
    /// The app in front is on the pass-through list: every key goes to it and no gesture or chord fires. Set from the
    /// foreground watcher thread; read in the callback (a volatile flag, no lock).
    /// </summary>
    public bool PassThrough
    {
        get => passThrough;
        set => passThrough = value;
    }

    /// <summary>Starts recording new keys (settings-shortcut-recorder). Gestures are off meanwhile; non-modifier keys
    /// are swallowed so they do not type. <paramref name="onOutput"/> runs on the hook thread and must only post.</summary>
    public void BeginCapture(ShortcutKind mode, Action<CaptureOutput> onOutput)
    {
        capture = new ShortcutCaptureMachine(mode);
        captureOutput = onOutput;
        captureSession.Begin();
        translateInPlace.Reset();
        convert.Reset();
        Log.Input.Info($"shortcut capture started mode={mode}");
    }

    /// <summary>Stops recording (the field lost focus). Call on the hook thread.</summary>
    public void CancelCapture()
    {
        if (capture is null)
        {
            return;
        }

        var report = captureOutput;
        var output = capture.Abort();
        EndCapture();
        if (output != CaptureOutput.Pending)
        {
            report?.Invoke(output);
        }
    }

    private void EndCapture()
    {
        capture = null;
        captureOutput = null;
        captureSession.End();
    }

    private void FeedCapture(uint vk, RawKeyEvent e, bool isDown, bool isRepeat)
    {
        if (capture is null)
        {
            return;
        }

        var key = new CaptureKey(KeyFor(vk), e.ScanCode & 0xFF, e.IsExtended, vk);
        var result = capture.Handle(key, isDown, isRepeat);
        if (result == CaptureOutput.Pending)
        {
            return;
        }

        var report = captureOutput;
        if (capture.IsFinished)
        {
            EndCapture();
            Log.Input.Info($"shortcut capture ended result={result.GetType().Name}");
        }

        report?.Invoke(result);
    }

    private void ApplyPushToTalk(GestureEngineConfig c)
    {
        Core.Settings.PushToTalkConfigurator.Apply(c.Dictation, dictation);
        Core.Settings.PushToTalkConfigurator.Apply(c.VoiceTranslation, voiceTranslation);
    }

    /// <summary>Entering a pass-through app: drop every running gesture. A hold that started gets its stop, so the
    /// recording does not run on with the key-up unseen.</summary>
    // OPEN-QUESTION: pass-through turns off every gesture, Esc cancel included.
    private void EnterPassThrough()
    {
        if (dictation.IsHoldingToRecord)
        {
            output.Post(new GestureEvent(GestureKind.DictationHoldStop));
        }

        ApplyPushToTalk(config);
        translateInPlace.Reset();
        convert.Reset();
        chordCounter.Reset();
        Log.Input.Info($"pass-through on");
    }

    private static ModifierTapGesture.Modifiers ToModifiers(ModifierFamilies families)
    {
        var m = ModifierTapGesture.Modifiers.None;
        if (families.HasFlag(ModifierFamilies.Ctrl))
        {
            m |= ModifierTapGesture.Modifiers.Ctrl;
        }

        if (families.HasFlag(ModifierFamilies.Alt))
        {
            m |= ModifierTapGesture.Modifiers.Alt;
        }

        if (families.HasFlag(ModifierFamilies.Shift))
        {
            m |= ModifierTapGesture.Modifiers.Shift;
        }

        if (families.HasFlag(ModifierFamilies.Win))
        {
            m |= ModifierTapGesture.Modifiers.Win;
        }

        return m;
    }

    /// <summary>A dictation or voice translation records: Esc ×3 and Ctrl+Enter are armed. Call on the hook thread.</summary>
    public void SetRecording(bool recording)
    {
        isRecording = recording;
        if (recording)
        {
            escape.Activate();

            // ForceSubmitService.activate: a new recording counts Force submit presses from zero.
            chordCounter.Reset();
            lastChord = null;
        }
        else
        {
            escape.Deactivate();
        }
    }

    /// <summary>P6 S2: true while a Translate meeting records, so Ctrl+Alt+B stays with the front app. Call on the
    /// hook thread.</summary>
    public void SetChapterSuppressed(bool suppressed) => isChapterSuppressed = suppressed;

    /// <summary>A meeting records: Ctrl+Alt+B and Esc ×3 are armed (Ctrl+Enter is not: Force submit is dictation only).
    /// Call on the hook thread.</summary>
    public void SetMeetingRecording(bool recording)
    {
        isMeetingRecording = recording;
        if (recording)
        {
            escape.Activate();
        }
        else if (!isRecording)
        {
            escape.Deactivate();
        }
    }

    /// <summary>
    /// P7 B: the full-screen calendar reminder is on screen. Windows may refuse it the focus, so the next plain Esc
    /// is swallowed and posts <see cref="GestureKind.ReminderDismiss"/>; it does not count toward Esc ×3
    /// (spec 12 section 4.2). OPEN-QUESTION Q58. Any thread (a volatile flag the callback reads).
    /// </summary>
    public bool ReminderEscapeArmed
    {
        get => reminderEscapeArmed;
        set => reminderEscapeArmed = value;
    }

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

        // A pass-through app is in front (not while recording a shortcut): keep the key state, fire nothing, swallow
        // only the ups of keys whose downs were swallowed before.
        if (passThrough && !captureSession.IsActive)
        {
            if (!wasPassThrough)
            {
                wasPassThrough = true;
                EnterPassThrough();
            }

            down[vk] = e.IsDown;
            if (e.IsDown)
            {
                return swallowedUntilUp[vk];
            }

            var held = swallowedUntilUp[vk];
            swallowedUntilUp[vk] = false;
            heldBackModifiers.RemoveAll(k => Normalize(k) == vk);
            return held;
        }

        wasPassThrough = false;

        if (!e.IsDown)
        {
            if (capture is not null)
            {
                FeedCapture(vk, e, isDown: false, isRepeat: false);
            }

            return ProcessUp(vk, e);
        }

        var isRepeat = down[vk];
        down[vk] = true;

        if (swallowedUntilUp[vk])
        {
            return true;
        }

        // P7 B (Q58): one Esc dismisses the full-screen reminder; the app behind does not get it.
        if (vk == VirtualKeys.Escape && !isRepeat && reminderEscapeArmed && capture is null && !AnyModifierDown())
        {
            reminderEscapeArmed = false;
            swallowedUntilUp[vk] = true;
            output.Post(new GestureEvent(GestureKind.ReminderDismiss));
            return true;
        }

        if (capture is not null)
        {
            FeedCapture(vk, e, isDown: true, isRepeat);
            if (IsModifier(vk))
            {
                // Modifiers pass, so no key stays stuck; a lone Alt must not open menus while it is recorded.
                ModifierChanged(vk, isDown: true, e.Time);
                if (Family(vk) == ModifierFamilies.Alt && !isRepeat)
                {
                    output.SendMenuMask();
                }

                return false;
            }

            swallowedUntilUp[vk] = true;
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
            && config.ConvertModifiers == (ModifierFamilies.Ctrl | ModifierFamilies.Shift)
            && convert.ChordDownPress >= 2 && (Family(vk) is ModifierFamilies.Ctrl or ModifierFamilies.Shift))
        {
            swallow = true;
            swallowedUntilUp[vk] = true;
            heldBackModifiers.Add(e);
        }

        // Menu mask: a tracked Alt went down (spec 01 sections 1.1 and 3.2, DECISIONS parity rules).
        var thisAltIsAGestureKey = Family(vk) == ModifierFamilies.Alt
            && ((KeyFor(vk) == config.Dictation.Key && dictation.IsMonitoring)
                || (KeyFor(vk) == config.VoiceTranslation.Key && voiceTranslation.IsMonitoring));
        var inplaceChordDown = config.TranslateInPlaceEnabled && config.TranslateInPlaceModifiers.HasFlag(ModifierFamilies.Alt)
            && InplaceModifiers() == ToModifiers(config.TranslateInPlaceModifiers);
        var convertChordDown = config.ConvertEnabled && config.ConvertModifiers.HasFlag(ModifierFamilies.Alt)
            && ConvertModifiers() == ToModifiers(config.ConvertModifiers);
        if (!captureSession.IsActive && (thisAltIsAGestureKey || inplaceChordDown || convertChordDown))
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

        if (config.CancelKey.IsKey(e.ScanCode & 0xFF, e.IsExtended) && FamiliesDown() == config.CancelKey.Modifiers)
        {
            // Observed, never swallowed.
            if (!isRepeat)
            {
                escape.HandleEscape(e.Time);
            }

            return swallow;
        }

        if (MatchChord(e.ScanCode & 0xFF, e.IsExtended) is (GestureKind chord, int presses))
        {
            swallowedUntilUp[vk] = true;
            if (!isRepeat)
            {
                if (lastChord != chord)
                {
                    chordCounter.Reset();
                }

                lastChord = chord;
                if (chordCounter.Register(e.Time, required: presses))
                {
                    output.Post(new GestureEvent(chord));
                }
            }

            return true;
        }

        return swallow;
    }

    /// <summary>The chord rows. A chord with Alt matches physical Left Alt only (and with Ctrl too, Left Ctrl only),
    /// so AltGr+letter still types; families outside the chord must be up.</summary>
    // OPEN-QUESTION: chords with Alt match the left keys only, so AltGr layouts keep typing.
    private (GestureKind Kind, int Presses)? MatchChord(uint scanCode, bool extended)
    {
        var families = FamiliesDown();
        bool Matches(ShortcutKeys.Chord c) =>
            c.IsKey(scanCode, extended) && families == c.Modifiers
            && (!c.Modifiers.HasFlag(ModifierFamilies.Alt) || !down[VirtualKeys.RightMenu])
            && (!c.Modifiers.HasFlag(ModifierFamilies.Alt | ModifierFamilies.Ctrl) || !down[VirtualKeys.RightControl]);

        // P5: Force submit is a recordable chord with a press count, live only while recording (ForceSubmitService).
        if (config.ForceSubmitEnabled && isRecording && Matches(config.ForceSubmitKeys))
        {
            return (GestureKind.ForceSubmit, config.ForceSubmitPressCount);
        }

        if (config.MeetingEnabled && Matches(config.MeetingKeys))
        {
            return (GestureKind.Meeting, 1);
        }

        if (config.TranslateSelectedTextEnabled && Matches(config.TranslateSelectedTextKeys))
        {
            return (GestureKind.TranslateSelectedText, config.TranslateSelectedTextPressCount);
        }

        if (config.HistoryPaletteEnabled && Matches(config.HistoryPaletteKeys))
        {
            return (GestureKind.HistoryPalette, config.HistoryPalettePressCount);
        }

        if (config.AddChapterEnabled && isMeetingRecording && !isChapterSuppressed && Matches(config.AddChapterKeys))
        {
            return (GestureKind.AddChapter, 1);
        }

        // P5: the additional shortcuts of Dictation and Translation toggle the mode, like a double tap.
        if (config.ToggleRecordingKeys is { } dictationKeys && Matches(dictationKeys))
        {
            return (GestureKind.DictationToggle, 1);
        }

        if (config.ToggleTranslationKeys is { } translationKeys && Matches(translationKeys))
        {
            return (GestureKind.VoiceTranslationToggle, 1);
        }

        // P6 S2: Translate meeting.
        if (config.MeetingTranslationKeys is { } meetingTranslationKeys && Matches(meetingTranslationKeys))
        {
            return (GestureKind.MeetingTranslation, 1);
        }

        return null;
    }

    private ModifierFamilies? ConvertPair() => config.ConvertEnabled ? config.ConvertModifiers : null;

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

    // Port of: InplaceTranslationHotkeyMonitor.modifiers(from:reserved:chord:), Windows keys. Ctrl and Alt count on
    // the left only: Right Ctrl and Right Alt (AltGr) are "other". Keys push-to-talk owns are "other".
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

        var pair = config.TranslateInPlaceModifiers;
        m |= Side(down[VirtualKeys.LeftControl], pair, ModifierFamilies.Ctrl, ModifierTapGesture.Modifiers.Ctrl);
        m |= Side(down[VirtualKeys.LeftMenu], pair, ModifierFamilies.Alt, ModifierTapGesture.Modifiers.Alt);
        m |= Side(down[VirtualKeys.LeftShift] || down[VirtualKeys.RightShift], pair, ModifierFamilies.Shift, ModifierTapGesture.Modifiers.Shift);
        if (down[VirtualKeys.RightControl] || down[VirtualKeys.RightMenu] || down[VirtualKeys.LeftWin] || down[VirtualKeys.RightWin])
        {
            m |= ModifierTapGesture.Modifiers.Other;
        }

        return m;
    }

    // Port of: TypingConvertMonitor modifiers. Left and right keys both count.
    private ModifierTapGesture.Modifiers ConvertModifiers()
    {
        var f = FamiliesDown();
        var pair = config.ConvertModifiers;
        var m = ModifierTapGesture.Modifiers.None;
        m |= Side(f.HasFlag(ModifierFamilies.Ctrl), pair, ModifierFamilies.Ctrl, ModifierTapGesture.Modifiers.Ctrl);
        m |= Side(f.HasFlag(ModifierFamilies.Alt), pair, ModifierFamilies.Alt, ModifierTapGesture.Modifiers.Alt);
        m |= Side(f.HasFlag(ModifierFamilies.Shift), pair, ModifierFamilies.Shift, ModifierTapGesture.Modifiers.Shift);
        if (f.HasFlag(ModifierFamilies.Win))
        {
            m |= ModifierTapGesture.Modifiers.Other;
        }

        return m;
    }

    /// <summary>A down key is its own bit when its family is in the pair, else "other".</summary>
    private static ModifierTapGesture.Modifiers Side(bool isDown, ModifierFamilies pair, ModifierFamilies family, ModifierTapGesture.Modifiers bit) =>
        !isDown ? ModifierTapGesture.Modifiers.None : pair.HasFlag(family) ? bit : ModifierTapGesture.Modifiers.Other;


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

    private bool AnyModifierDown()
    {
        for (var vk = VirtualKeys.LeftShift; vk <= VirtualKeys.RightMenu; vk++)
        {
            if (down[vk])
            {
                return true;
            }
        }

        return down[VirtualKeys.LeftWin] || down[VirtualKeys.RightWin];
    }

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
