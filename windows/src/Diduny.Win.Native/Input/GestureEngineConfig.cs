using Diduny.Win.Core.Gestures;
using Diduny.Win.Core.Settings;
using Diduny.Win.Core.Shortcuts;

namespace Diduny.Win.Native.Input;

/// <summary>Settings the engine reads. Changed only on the hook thread (KeyboardHook.Invoke).</summary>
public sealed record GestureEngineConfig
{
    public PushToTalkConfigurator.Config Dictation { get; init; } = new(ModifierKey.RightAlt, true, true, 2, 1.0);

    public PushToTalkConfigurator.Config VoiceTranslation { get; init; } = new(ModifierKey.RightShift, false, true, 2, 1.0);

    public bool TranslateInPlaceEnabled { get; init; } = true;

    public int TranslateInPlacePressCount { get; init; } = 2;

    /// <summary>The modifier families of translate in place. Ctrl and Alt match the left keys only (AltGr).</summary>
    public ModifierFamilies TranslateInPlaceModifiers { get; init; } = ModifierFamilies.Ctrl | ModifierFamilies.Alt;

    public bool ConvertEnabled { get; init; } = true;

    public int ConvertPressCount { get; init; } = 2;

    /// <summary>The modifier families of the layout swap; both sides count.</summary>
    public ModifierFamilies ConvertModifiers { get; init; } = ModifierFamilies.Ctrl | ModifierFamilies.Shift;

    /// <summary>Windows switches layouts on Ctrl+Shift (HKCU\Keyboard Layout\Toggle).</summary>
    public bool LayoutToggleIsCtrlShift { get; init; }

    public bool EscapeCancelEnabled { get; init; } = true;

    public int EscapeCancelPressCount { get; init; } = 3;

    public bool EscapeCancelSaveAudio { get; init; } = true;

    /// <summary>The cancel key (Esc by default): observed, never swallowed.</summary>
    public ShortcutKeys.Chord CancelKey { get; init; } = ShortcutRules.Escape;

    public bool MeetingEnabled { get; init; } = true;

    public ShortcutKeys.Chord MeetingKeys { get; init; } = Chord(ShortcutAction.Meeting);

    public bool TranslateSelectedTextEnabled { get; init; } = true;

    public ShortcutKeys.Chord TranslateSelectedTextKeys { get; init; } = Chord(ShortcutAction.TranslateSelectedText);

    public int TranslateSelectedTextPressCount { get; init; } = 1;

    public bool AddChapterEnabled { get; init; } = true;

    public ShortcutKeys.Chord AddChapterKeys { get; init; } = Chord(ShortcutAction.AddChapter);

    public bool HistoryPaletteEnabled { get; init; } = true;

    public ShortcutKeys.Chord HistoryPaletteKeys { get; init; } = Chord(ShortcutAction.HistoryPalette);

    public bool ForceSubmitEnabled { get; init; } = true;

    /// <summary>The engine config of the stored settings. The host applies it with KeyboardHook.Invoke.</summary>
    public static GestureEngineConfig From(SettingsStore settings, bool layoutToggleIsCtrlShift)
    {
        ArgumentNullException.ThrowIfNull(settings);
        var dictation = PushToTalkConfigurator.Dictation(settings);
        return new GestureEngineConfig
        {
            // A Shift key never holds (Filter Keys).
            Dictation = dictation with { Hold = dictation.Hold && ShortcutRules.HoldAllowed(dictation.Key) },
            VoiceTranslation = PushToTalkConfigurator.Translation(settings),
            TranslateInPlaceEnabled = settings.IsShortcutEnabled(ShortcutAction.TranslateInPlace),
            TranslateInPlacePressCount = settings.ShortcutPressCount(ShortcutAction.TranslateInPlace),
            TranslateInPlaceModifiers = settings.ShortcutKeysFor(ShortcutAction.TranslateInPlace)!.Families,
            ConvertEnabled = settings.IsShortcutEnabled(ShortcutAction.SwapSelectionLayout),
            ConvertPressCount = settings.ShortcutPressCount(ShortcutAction.SwapSelectionLayout),
            ConvertModifiers = settings.ShortcutKeysFor(ShortcutAction.SwapSelectionLayout)!.Families,
            LayoutToggleIsCtrlShift = layoutToggleIsCtrlShift,
            EscapeCancelEnabled = settings.EscapeCancelEnabled,
            EscapeCancelPressCount = settings.EscapeCancelPressCount,
            EscapeCancelSaveAudio = settings.EscapeCancelSaveAudio,
            CancelKey = (ShortcutKeys.Chord)settings.ShortcutKeysFor(ShortcutAction.Cancel)!,
            MeetingEnabled = settings.IsShortcutEnabled(ShortcutAction.Meeting),
            MeetingKeys = (ShortcutKeys.Chord)settings.ShortcutKeysFor(ShortcutAction.Meeting)!,
            TranslateSelectedTextEnabled = settings.IsShortcutEnabled(ShortcutAction.TranslateSelectedText),
            TranslateSelectedTextKeys = (ShortcutKeys.Chord)settings.ShortcutKeysFor(ShortcutAction.TranslateSelectedText)!,
            TranslateSelectedTextPressCount = settings.ShortcutPressCount(ShortcutAction.TranslateSelectedText),
            AddChapterEnabled = settings.IsShortcutEnabled(ShortcutAction.AddChapter),
            AddChapterKeys = (ShortcutKeys.Chord)settings.ShortcutKeysFor(ShortcutAction.AddChapter)!,
            HistoryPaletteEnabled = settings.IsShortcutEnabled(ShortcutAction.HistoryPalette),
            HistoryPaletteKeys = (ShortcutKeys.Chord)settings.ShortcutKeysFor(ShortcutAction.HistoryPalette)!,
            ForceSubmitEnabled = settings.ForceSubmitEnabled,
        };
    }

    private static ShortcutKeys.Chord Chord(ShortcutAction action) => (ShortcutKeys.Chord)ShortcutRules.Default(action);
}
