using Diduny.Win.Core.Settings;
using Diduny.Win.Core.Typing.Papuga;
using TypingHistoryRetention = Diduny.Win.Core.Typing.Papuga.ReplacementHistoryRetention;
using TypingSensitivity = Diduny.Win.Core.Typing.Papuga.AutoFixSensitivityPreset;

namespace Diduny.Win.Core.Typing.Pages;

/// <summary>The word lists the Decisions tab and the Replacements group change.</summary>
public interface ITypingWordLists
{
    IReadOnlyList<CustomAutoReplaceRule> CustomReplaceRules { get; }

    IReadOnlyList<string> NeverFixWords { get; }

    /// <summary>Port of: VocabularyStore.addReplacement: inserts at index 0 unless a rule for that source exists (case-insensitive).</summary>
    void AddReplacement(string source, string target);

    void RemoveReplacement(Guid id);

    /// <summary>Port of: SettingsStorage.addTypingNeverFixWord: trimmed, no case-insensitive duplicate.</summary>
    void AddNeverFixWord(string rawWord);
}

// P8 S4, spec 13 section 14: the pages' view of the typing settings. Every typing.* key goes through S2's
// SettingsStore.Typing.cs (the same key names, defaults and rule format as the engine); only the typing test speed is
// read here directly.
/// <summary>The <c>typing.*</c> keys the Mistyping, Typing test and Vocabulary pages read and write. Each write is immediate.</summary>
public sealed class TypingPageSettings(SettingsStore store) : ITypingWordLists
{
    public const string EnabledKey = SettingsStore.Keys.TypingEnabled;
    public const string SensitivityKey = SettingsStore.Keys.TypingSensitivity;
    public const string SwitchLayoutAfterFixKey = SettingsStore.Keys.TypingSwitchLayoutAfterFix;
    public const string DisabledAppsKey = SettingsStore.Keys.TypingDisabledApps;
    public const string LearnVocabularyKey = SettingsStore.Keys.TypingLearnVocabulary;
    public const string HistoryRetentionKey = SettingsStore.Keys.TypingHistoryRetention;
    public const string NeverFixWordsKey = SettingsStore.Keys.TypingNeverFixWords;
    public const string CustomReplaceRulesKey = SettingsStore.Keys.TypingCustomReplaceRules;
    public const string TypingSpeedKey = "typingSpeedWordsPerMinute";
    public const string UndoHotkeyEnabledKey = SettingsStore.Keys.UndoLayoutFixHotkeyEnabled;

    /// <summary>Windows "&lt;id&gt;ShortcutKeys" text of the undo shortcut (no default, spec 13 section 8).</summary>
    public const string UndoShortcutKeysKey = SettingsStore.Keys.UndoLayoutFixShortcutKeys;

    public SettingsStore Store => store;

    /// <summary>"Fix wrong-layout text as I type".</summary>
    public bool Enabled
    {
        get => store.TypingEnabled;
        set => store.TypingEnabled = value;
    }

    public TypingSensitivity Sensitivity
    {
        get => store.TypingSensitivity;
        set => store.TypingSensitivity = value;
    }

    public bool SwitchLayoutAfterFix
    {
        get => store.TypingSwitchLayoutAfterFix;
        set => store.TypingSwitchLayoutAfterFix = value;
    }

    public bool UndoHintEnabled
    {
        get => store.TypingUndoHintEnabled;
        set => store.TypingUndoHintEnabled = value;
    }

    /// <summary>Image names (<c>code.exe</c>), lowercase, in the order added. Empty by default.</summary>
    public IReadOnlyList<string> DisabledApps
    {
        get => store.TypingDisabledApps;
        set => store.TypingDisabledApps = value;
    }

    public bool LearnVocabulary
    {
        get => store.TypingLearnVocabulary;
        set => store.TypingLearnVocabulary = value;
    }

    public bool ConvertEnabled
    {
        get => store.TypingConvertEnabled;
        set => store.TypingConvertEnabled = value;
    }

    /// <summary>2 or 3.</summary>
    public int ConvertPressCount
    {
        get => store.TypingConvertPressCount;
        set => store.TypingConvertPressCount = value;
    }

    /// <summary>"Undo the last layout fix" switch: on when unset (Mac <c>switchValue</c>).</summary>
    public bool UndoHotkeyEnabled
    {
        get => store.UndoLayoutFixHotkeyEnabled;
        set => store.UndoLayoutFixHotkeyEnabled = value;
    }

    /// <summary>The recorded undo keys as <c>ShortcutKeys</c> text; null when none (the default).</summary>
    public string? UndoShortcutKeys
    {
        get => store.UndoLayoutFixShortcutKeys;
        set => store.UndoLayoutFixShortcutKeys = value;
    }

    public double TypingSpeedWordsPerMinute
    {
        get => TypingSpeed.Sanitized(store.GetDouble(TypingSpeedKey) ?? TypingSpeed.DefaultWordsPerMinute);
        set => store.Set(TypingSpeedKey, TypingSpeed.Sanitized(value));
    }

    public TypingHistoryRetention HistoryRetention
    {
        get => store.TypingHistoryRetention;
        set => store.TypingHistoryRetention = value;
    }

    public IReadOnlyList<string> NeverFixWords => store.TypingNeverFixWords;

    public IReadOnlyList<CustomAutoReplaceRule> CustomReplaceRules
    {
        get => store.TypingCustomReplaceRules;
        set => store.TypingCustomReplaceRules = value;
    }

    public void AddReplacement(string source, string target)
    {
        var rules = CustomReplaceRules;
        if (rules.Any(r => string.Equals(r.Source, source, StringComparison.CurrentCultureIgnoreCase)))
        {
            return;
        }

        CustomReplaceRules = [new CustomAutoReplaceRule { Source = source, Target = target }, .. rules];
    }

    public void RemoveReplacement(Guid id) => CustomReplaceRules = [.. CustomReplaceRules.Where(r => r.Id != id)];

    public void AddNeverFixWord(string rawWord)
    {
        ArgumentNullException.ThrowIfNull(rawWord);
        store.AddTypingNeverFixWord(rawWord);
    }
}
