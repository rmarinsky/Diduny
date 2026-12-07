using System.Text.Json;
using System.Text.Json.Serialization;
using Diduny.Win.Core.Settings;

namespace Diduny.Win.Core.Typing.Pages;

// Port of: AutoFixSensitivityPreset raw values (Packages/PapugaKit/Sources/PapugaKit/Core/TypingSettings.swift)
public enum TypingSensitivity
{
    Careful,
    Balanced,
    MoreHints,
}

// Port of: ReplacementHistoryRetention (Packages/PapugaKit/Sources/PapugaKit/Core/ReplacementHistoryRetention.swift)
public enum TypingHistoryRetention
{
    OneWeek,
    OneMonth,
    ThreeMonths,
    Forever,
}

/// <summary>One "replace as you type" rule as the pages show and edit it (<c>typing.customReplaceRules</c>).</summary>
public sealed record TypingReplaceRule(
    [property: JsonPropertyName("id")] Guid Id,
    [property: JsonPropertyName("source")] string Source,
    [property: JsonPropertyName("target")] string Target,
    [property: JsonPropertyName("createdAt")] DateTimeOffset CreatedAt,
    [property: JsonPropertyName("createdFromRecommendation")] bool CreatedFromRecommendation = false,
    [property: JsonPropertyName("matchesFullToken")] bool? MatchesFullToken = false);

/// <summary>The word lists the Decisions tab and the Replacements group change.</summary>
public interface ITypingWordLists
{
    IReadOnlyList<TypingReplaceRule> CustomReplaceRules { get; }

    IReadOnlyList<string> NeverFixWords { get; }

    /// <summary>Port of: VocabularyStore.addReplacement: inserts at index 0 unless a rule for that source exists (case-insensitive).</summary>
    void AddReplacement(string source, string target);

    void RemoveReplacement(Guid id);

    /// <summary>Port of: SettingsStorage.addTypingNeverFixWord: trimmed, no case-insensitive duplicate.</summary>
    void AddNeverFixWord(string rawWord);
}

// P8 S4 adapter, spec 13 section 14. S2 owns SettingsStore.Typing.cs and adds the typing.* properties there; until the
// streams merge, the pages read and write the same keys through the store's public key/value API.
// INTEGRATION (P8): replace the bodies with S2's SettingsStore properties (same key names and defaults). The rule
// list is stored here as a JSON string (Mac: JSON data in UserDefaults); S2's format wins at the merge.
/// <summary>The <c>typing.*</c> keys the Mistyping, Typing test and Vocabulary pages read and write. Each write is immediate.</summary>
public sealed class TypingPageSettings(SettingsStore store) : ITypingWordLists
{
    public const string EnabledKey = "typing.enabled";
    public const string SensitivityKey = "typing.sensitivity";
    public const string SwitchLayoutAfterFixKey = "typing.switchLayoutAfterFix";
    public const string DisabledAppsKey = "typing.disabledApps";
    public const string LearnVocabularyKey = "typing.learnVocabulary";
    public const string HistoryRetentionKey = "typing.historyRetention";
    public const string NeverFixWordsKey = "typing.neverFixWords";
    public const string CustomReplaceRulesKey = "typing.customReplaceRules";
    public const string TypingSpeedKey = "typingSpeedWordsPerMinute";
    public const string UndoHotkeyEnabledKey = "undoLayoutFixHotkeyEnabled";

    /// <summary>Windows "&lt;id&gt;ShortcutKeys" text of the undo shortcut (no default, spec 13 section 8).</summary>
    public const string UndoShortcutKeysKey = "undoLayoutFixShortcutKeys";

    private static readonly JsonSerializerOptions RuleJson = new() { DefaultIgnoreCondition = JsonIgnoreCondition.Never };

    public SettingsStore Store => store;

    /// <summary>"Fix wrong-layout text as I type".</summary>
    public bool Enabled
    {
        get => store.GetBool(EnabledKey) ?? true;
        set => store.Set(EnabledKey, value);
    }

    public TypingSensitivity Sensitivity
    {
        get => store.GetString(SensitivityKey) switch
        {
            "careful" => TypingSensitivity.Careful,
            "moreHints" => TypingSensitivity.MoreHints,
            _ => TypingSensitivity.Balanced,
        };
        set => store.Set(SensitivityKey, value switch
        {
            TypingSensitivity.Careful => "careful",
            TypingSensitivity.MoreHints => "moreHints",
            _ => "balanced",
        });
    }

    public bool SwitchLayoutAfterFix
    {
        get => store.GetBool(SwitchLayoutAfterFixKey) ?? true;
        set => store.Set(SwitchLayoutAfterFixKey, value);
    }

    public bool UndoHintEnabled
    {
        get => store.TypingUndoHintEnabled;
        set => store.TypingUndoHintEnabled = value;
    }

    /// <summary>Image names (<c>code.exe</c>), lowercase, in the order added. Empty by default.</summary>
    public IReadOnlyList<string> DisabledApps
    {
        get => store.GetStringArray(DisabledAppsKey) ?? [];
        set => store.SetStringArray(DisabledAppsKey, value);
    }

    public bool LearnVocabulary
    {
        get => store.GetBool(LearnVocabularyKey) ?? true;
        set => store.Set(LearnVocabularyKey, value);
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
        get => store.GetBool(UndoHotkeyEnabledKey) ?? true;
        set => store.Set(UndoHotkeyEnabledKey, value);
    }

    /// <summary>The recorded undo keys as <c>ShortcutKeys</c> text; null when none (the default).</summary>
    public string? UndoShortcutKeys
    {
        get => store.GetString(UndoShortcutKeysKey);
        set => store.Set(UndoShortcutKeysKey, value);
    }

    public double TypingSpeedWordsPerMinute
    {
        get => TypingSpeed.Sanitized(store.GetDouble(TypingSpeedKey) ?? TypingSpeed.DefaultWordsPerMinute);
        set => store.Set(TypingSpeedKey, TypingSpeed.Sanitized(value));
    }

    public TypingHistoryRetention HistoryRetention
    {
        get => store.GetString(HistoryRetentionKey) switch
        {
            "oneWeek" => TypingHistoryRetention.OneWeek,
            "threeMonths" => TypingHistoryRetention.ThreeMonths,
            "forever" => TypingHistoryRetention.Forever,
            _ => TypingHistoryRetention.OneMonth,
        };
        set => store.Set(HistoryRetentionKey, value switch
        {
            TypingHistoryRetention.OneWeek => "oneWeek",
            TypingHistoryRetention.ThreeMonths => "threeMonths",
            TypingHistoryRetention.Forever => "forever",
            _ => "oneMonth",
        });
    }

    public IReadOnlyList<string> NeverFixWords => store.GetStringArray(NeverFixWordsKey) ?? [];

    public IReadOnlyList<TypingReplaceRule> CustomReplaceRules
    {
        get
        {
            if (store.GetString(CustomReplaceRulesKey) is not { Length: > 0 } json)
            {
                return [];
            }

            try
            {
                return JsonSerializer.Deserialize<List<TypingReplaceRule>>(json, RuleJson) ?? [];
            }
            catch (JsonException)
            {
                return [];
            }
        }

        set => store.Set(CustomReplaceRulesKey, JsonSerializer.Serialize(value, RuleJson));
    }

    public void AddReplacement(string source, string target)
    {
        var rules = CustomReplaceRules;
        if (rules.Any(r => string.Equals(r.Source, source, StringComparison.CurrentCultureIgnoreCase)))
        {
            return;
        }

        CustomReplaceRules = [new TypingReplaceRule(Guid.NewGuid(), source, target, DateTimeOffset.UtcNow), .. rules];
    }

    public void RemoveReplacement(Guid id) => CustomReplaceRules = [.. CustomReplaceRules.Where(r => r.Id != id)];

    public void AddNeverFixWord(string rawWord)
    {
        ArgumentNullException.ThrowIfNull(rawWord);
        var word = rawWord.Trim();
        var words = NeverFixWords;
        if (word.Length == 0 || words.Any(w => string.Equals(w, word, StringComparison.CurrentCultureIgnoreCase)))
        {
            return;
        }

        store.SetStringArray(NeverFixWordsKey, [.. words, word]);
    }
}
