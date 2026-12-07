using Diduny.Win.Core.Gestures;
using Diduny.Win.Core.Net;
using Diduny.Win.Core.Shortcuts;
using Diduny.Win.Native.Input;

namespace Diduny.Win.Services;

/// <summary>Names of keys, actions and languages for the settings pages; every word comes from the resources.</summary>
public static class ShortcutText
{
    /// <summary>"Right Alt", "Ctrl+Alt", "Ctrl+Alt+T", "Esc".</summary>
    public static string Keys(Localizer strings, ShortcutKeys? keys)
    {
        ArgumentNullException.ThrowIfNull(strings);
        return keys switch
        {
            null => strings["Shortcut_NotSet"],
            ShortcutKeys.Modifier m => strings["Key_" + m.Key],
            ShortcutKeys.Pair p => Families(strings, p.Modifiers),
            ShortcutKeys.Chord c => string.Join('+', ShortcutKeys.FamilyOrder(c.Modifiers).Select(f => strings["Key_" + f])
                .Append(KeyNames.Name(c.ScanCode, c.Extended, c.VirtualKey))),
            _ => string.Empty,
        };
    }

    public static string Families(Localizer strings, ModifierFamilies families) =>
        string.Join('+', ShortcutKeys.FamilyOrder(families).Select(f => strings["Key_" + f]));

    public static string Action(Localizer strings, ShortcutAction action) => strings[action switch
    {
        ShortcutAction.Dictation => "Modes_Dictation",
        ShortcutAction.VoiceTranslation => "Modes_Translation",
        ShortcutAction.TranslateInPlace => "Modes_ReplaceWithTranslation",
        ShortcutAction.SwapSelectionLayout => "Modes_SwapLayout",
        ShortcutAction.Cancel => "Modes_CancelRecording",
        ShortcutAction.TranslateSelectedText => "Modes_TranslateSelectedText",
        ShortcutAction.Meeting => "Modes_Meeting",
        ShortcutAction.HistoryPalette => "Modes_HistoryPalette",
        ShortcutAction.ForceSubmit => "Modes_ForceSubmit",
        ShortcutAction.ToggleRecording => "Modes_DictationAdditional",
        ShortcutAction.ToggleTranslation => "Modes_TranslationAdditional",
        ShortcutAction.MeetingTranslation => "MeetingTr_ShortcutLabel", // P6 S2
        _ => "Modes_AddChapter",
    }];

    /// <summary>A language name from the resources; a code outside the 60 Cloud languages shows as its code.</summary>
    public static string Language(Localizer strings, string code)
    {
        ArgumentNullException.ThrowIfNull(strings);
        return SupportedLanguage.NormalizedCode(code) is { } cloud ? strings["Lang_" + cloud] : code.ToUpperInvariant();
    }
}
