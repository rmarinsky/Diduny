namespace Diduny.Win.Native.Input;

/// <summary>What a keyboard gesture asks the app to do. Ids match shared/shortcuts.json action ids.</summary>
public enum GestureKind
{
    /// <summary>dictation: the hold delay passed with Right Alt still down (Mac onKeyDown).</summary>
    DictationHoldStart,

    /// <summary>dictation: Right Alt released after a started hold (Mac onKeyUp).</summary>
    DictationHoldStop,

    /// <summary>dictation: another key after the hold started. Cancel, discard the audio, paste nothing.</summary>
    DictationHoldAbort,

    /// <summary>dictation: tapped twice (hands-free toggle).</summary>
    DictationToggle,

    /// <summary>voiceTranslation: Right Shift tapped twice.</summary>
    VoiceTranslationToggle,

    /// <summary>translateInPlace: Left Ctrl + Left Alt tapped twice.</summary>
    TranslateInPlace,

    /// <summary>swapSelectionLayout: Ctrl + Shift tapped twice.</summary>
    SwapSelectionLayout,

    /// <summary>cancel: an intermediate Esc. A = presses so far, B = presses required.</summary>
    CancelProgress,

    /// <summary>cancel: the last Esc. Flag = keep the audio.</summary>
    Cancel,

    Meeting,
    TranslateSelectedText,
    AddChapter,
    HistoryPalette,
    ForceSubmit,

    /// <summary>P6 S2: the Translate meeting shortcut (no default).</summary>
    MeetingTranslation,

    /// <summary>P7 B: the one Esc that dismisses the full-screen calendar reminder (spec 12 section 4.2, Q58).</summary>
    ReminderDismiss,
}

public readonly record struct GestureEvent(GestureKind Kind, int A = 0, int B = 0, bool Flag = false);

/// <summary>Where the engine sends its results. Every method is called on the hook thread and must only queue work.</summary>
public interface IGestureOutput
{
    /// <summary>Post a gesture to the app (UI) thread. Never waits.</summary>
    void Post(GestureEvent gesture);

    /// <summary>Send the menu-mask key right after the current callback returns.</summary>
    void SendMenuMask();

    /// <summary>Inject these key events (with the marker) right after the current callback returns.</summary>
    void Replay(IReadOnlyList<RawKeyEvent> keys);
}
