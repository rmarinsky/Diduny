using System.Text.Json;
using System.Text.Json.Nodes;
using Diduny.Win.Core.Typing.Papuga;

namespace Diduny.Win.Core.Settings;

// Port of: SettingsStorage+Typing (Diduny/Core/Storage/SettingsStorage+Typing.swift). Every key starts with
// "typing.". Mac typing.convertPair is not ported: Windows has only Ctrl+Shift (spec 13 section 10).
public sealed partial class SettingsStore
{
    /// <summary>"Fix wrong-layout text as I type": on until the user turns it off.</summary>
    public bool TypingEnabled
    {
        get => GetBool(Keys.TypingEnabled) ?? true;
        set => Set(Keys.TypingEnabled, value);
    }

    /// <summary>"How often to fix". Unset or unknown reads Balanced.</summary>
    public AutoFixSensitivityPreset TypingSensitivity
    {
        get => AutoFixSensitivityPresets.FromRawValue(GetString(Keys.TypingSensitivity)) ?? AutoFixSensitivityPreset.Balanced;
        set => Set(Keys.TypingSensitivity, value.RawValue());
    }

    /// <summary>After a fix, switch the keyboard layout to the language of the fixed word. Default on.</summary>
    public bool TypingSwitchLayoutAfterFix
    {
        get => GetBool(Keys.TypingSwitchLayoutAfterFix) ?? true;
        set => Set(Keys.TypingSwitchLayoutAfterFix, value);
    }

    /// <summary>"Convert the selection to the other layout": on until the user turns it off.</summary>
    public bool TypingConvertEnabled
    {
        get => GetBool(Keys.TypingConvertEnabled) ?? true;
        set => Set(Keys.TypingConvertEnabled, value);
    }

    /// <summary>How many times the Convert pair is pressed together: 2 or 3 (1 reads as 2). Unset reads 2.</summary>
    public int TypingConvertPressCount
    {
        get => Math.Max(ValidPressCount(GetInt(Keys.TypingConvertPressCount), fallback: 2), 2);
        set => Set(Keys.TypingConvertPressCount, Math.Clamp(value, 1, 3));
    }

    /// <summary>The hint after a fix or a Convert ("Swapped"). Feeds Papuga's <c>autoFixToastEnabled</c>. Default on.</summary>
    public bool TypingUndoHintEnabled
    {
        get => GetBool(Keys.TypingUndoHintEnabled) ?? true;
        set => Set(Keys.TypingUndoHintEnabled, value);
    }

    /// <summary>"Add words I keep typing to Vocabulary": on until the user turns it off.</summary>
    public bool TypingLearnVocabulary
    {
        get => GetBool(Keys.TypingLearnVocabulary) ?? true;
        set => Set(Keys.TypingLearnVocabulary, value);
    }

    /// <summary>How long the decision log is kept. A month until the user changes it.</summary>
    public ReplacementHistoryRetention TypingHistoryRetention
    {
        get => ReplacementHistoryRetentions.FromRawValue(GetString(Keys.TypingHistoryRetention)) ?? ReplacementHistoryRetention.OneMonth;
        set => Set(Keys.TypingHistoryRetention, value.RawValue());
    }

    /// <summary>Process image names (lowercase, for example <c>code.exe</c>) of the apps where nothing is fixed, in the
    /// order added (spec 13 section 9).</summary>
    public IReadOnlyList<string> TypingDisabledApps
    {
        get => GetStringArray(Keys.TypingDisabledApps) ?? [];
        set => SetStringArray(Keys.TypingDisabledApps, value);
    }

    /// <summary>The typing rhythm the engine measured, kept for the next launch; written by the engine on stop. 0 = never.
    /// Mac posts no change notification for this key (nor for the next two); the host does not restart the engine for
    /// them (<see cref="IsTypingEngineKey"/>).</summary>
    public double TypingCadenceAverageGap
    {
        get => GetDouble(Keys.TypingCadenceAverageGap) ?? 0;
        set => Set(Keys.TypingCadenceAverageGap, value);
    }

    /// <summary>The words marked "Never replace", in the order they were added.</summary>
    public IReadOnlyList<string> TypingNeverFixWords
    {
        get => GetStringArray(Keys.TypingNeverFixWords) ?? [];
        set => SetStringArray(Keys.TypingNeverFixWords, value);
    }

    /// <summary>The replace rules made from accepted proposals, stored as JSON (Mac Codable shape).</summary>
    public IReadOnlyList<CustomAutoReplaceRule> TypingCustomReplaceRules
    {
        get => GetNode(Keys.TypingCustomReplaceRules) is JsonArray array ? CustomAutoReplaceRuleJson.Decode(array) : [];
        set => SetNode(Keys.TypingCustomReplaceRules, CustomAutoReplaceRuleJson.Encode(value));
    }

    public void AddTypingNeverFixWord(string rawWord)
    {
        var word = rawWord.Trim();
        var words = TypingNeverFixWords;
        if (word.Length == 0 || words.Any(w => string.Equals(w, word, StringComparison.OrdinalIgnoreCase)))
        {
            return;
        }

        TypingNeverFixWords = [.. words, word];
    }

    public void RemoveTypingNeverFixWord(string rawWord)
    {
        var word = rawWord.Trim();
        TypingNeverFixWords = [.. TypingNeverFixWords.Where(w => !string.Equals(w, word, StringComparison.OrdinalIgnoreCase))];
    }

    /// <summary>"Undo the last layout fix" switch: on when unset (Mac <c>undoLayoutFixHotkeyEnabled</c>).</summary>
    public bool UndoLayoutFixHotkeyEnabled
    {
        get => GetBool(Keys.UndoLayoutFixHotkeyEnabled) ?? true;
        set => Set(Keys.UndoLayoutFixHotkeyEnabled, value);
    }

    /// <summary>The recorded undo keys as <see cref="Shortcuts.ShortcutKeys"/> text; null when none (the default, spec 13
    /// section 8).</summary>
    public string? UndoLayoutFixShortcutKeys
    {
        get => GetString(Keys.UndoLayoutFixShortcutKeys);
        set => Set(Keys.UndoLayoutFixShortcutKeys, value);
    }

    // Port of: SettingsStorage.typingUndoShortcut (Diduny/Core/Storage/SettingsStorage+Typing.swift)
    /// <summary>The undo shortcut the engine matches on every key: null while the switch is off or no key chord is
    /// recorded. Windows: by scan code (0xE000 added for an extended key), the modifier families as the engine's.</summary>
    public AutoFixUndoShortcut? TypingUndoShortcut
    {
        get
        {
            if (!UndoLayoutFixHotkeyEnabled || Shortcuts.ShortcutKeys.Parse(UndoLayoutFixShortcutKeys) is not Shortcuts.ShortcutKeys.Chord chord)
            {
                return null;
            }

            var modifiers = TypingModifiers.None;
            modifiers |= chord.Modifiers.HasFlag(Gestures.ModifierFamilies.Ctrl) ? TypingModifiers.Ctrl : TypingModifiers.None;
            modifiers |= chord.Modifiers.HasFlag(Gestures.ModifierFamilies.Alt) ? TypingModifiers.Alt : TypingModifiers.None;
            modifiers |= chord.Modifiers.HasFlag(Gestures.ModifierFamilies.Shift) ? TypingModifiers.Shift : TypingModifiers.None;
            modifiers |= chord.Modifiers.HasFlag(Gestures.ModifierFamilies.Win) ? TypingModifiers.Win : TypingModifiers.None;
            return new AutoFixUndoShortcut((ushort)(chord.ScanCode | (chord.Extended ? 0xE000u : 0u)), modifiers);
        }
    }

    /// <summary>What the engine reads (Mac <c>typingSettings</c>): the preset, the switch policy, the toast, the app
    /// list, the cadence, the allowlist (never-fix words + speech Vocabulary terms, de-duplicated ignoring case), the
    /// rules and the retention. Built fresh on each read.</summary>
    public TypingSettings TypingSettings
    {
        get
        {
            var seen = new HashSet<string>(StringComparer.Ordinal);
            return new TypingSettings().Applying(TypingSensitivity) with
            {
                AutoFixLayoutSwitchPolicy = SwiftRawValue.Of(TypingSwitchLayoutAfterFix
                    ? AutoFixLayoutSwitchPolicy.AlwaysSwitchToReplacementLayout
                    : AutoFixLayoutSwitchPolicy.KeepCurrentLayout),
                AutoFixToastEnabled = TypingUndoHintEnabled,
                AutoFixBlocklist = TypingDisabledApps,
                TypingCadenceAverageGap = TypingCadenceAverageGap,
                AutoFixAllowlist = [.. TypingNeverFixWords.Concat(SpeechVocabularyTerms).Where(w => seen.Add(w.ToLowerInvariant()))],
                CustomAutoReplaceRules = TypingCustomReplaceRules,
                ReplacementHistoryRetention = TypingHistoryRetention.RawValue(),
            };
        }
    }

    /// <summary>A change of this key must make the host re-check the engine (Mac <c>typingSettingsChanged</c>): every
    /// typing.* key except the three the engine writes itself, plus the Vocabulary terms the allowlist reads.</summary>
    public static bool IsTypingEngineKey(string key) =>
        (key.StartsWith("typing.", StringComparison.Ordinal)
            && key is not (Keys.TypingCadenceAverageGap or Keys.TypingNeverFixWords or Keys.TypingCustomReplaceRules))
        || key == Keys.SpeechVocabularyTerms;

    public static partial class Keys
    {
        public const string TypingEnabled = "typing.enabled";
        public const string TypingSensitivity = "typing.sensitivity";
        public const string TypingSwitchLayoutAfterFix = "typing.switchLayoutAfterFix";
        public const string TypingConvertEnabled = "typing.convertEnabled";
        public const string TypingConvertPressCount = "typing.convertPressCount";
        public const string TypingUndoHintEnabled = "typing.undoHintEnabled";
        public const string TypingDisabledApps = "typing.disabledApps";
        public const string TypingCadenceAverageGap = "typing.cadenceAverageGap";
        public const string TypingNeverFixWords = "typing.neverFixWords";
        public const string TypingCustomReplaceRules = "typing.customReplaceRules";
        public const string TypingLearnVocabulary = "typing.learnVocabulary";
        public const string TypingHistoryRetention = "typing.historyRetention";
        public const string UndoLayoutFixHotkeyEnabled = "undoLayoutFixHotkeyEnabled";
        public const string UndoLayoutFixShortcutKeys = "undoLayoutFixShortcutKeys";
    }
}

/// <summary>Mac <c>JSONEncoder</c> shape of <see cref="CustomAutoReplaceRule"/>: id (UUID string), source, target,
/// createdAt (seconds since 2001-01-01, Foundation's default date encoding), createdFromRecommendation,
/// matchesFullToken (absent = null).</summary>
internal static class CustomAutoReplaceRuleJson
{
    private static readonly DateTimeOffset ReferenceDate = new(2001, 1, 1, 0, 0, 0, TimeSpan.Zero);

    public static IReadOnlyList<CustomAutoReplaceRule> Decode(JsonArray array)
    {
        var rules = new List<CustomAutoReplaceRule>(array.Count);
        foreach (var node in array)
        {
            try
            {
                if (node is not JsonObject item
                    || item["source"]?.GetValue<string>() is not { } source
                    || item["target"]?.GetValue<string>() is not { } target)
                {
                    return [];
                }

                rules.Add(new CustomAutoReplaceRule
                {
                    Id = Guid.TryParse(item["id"]?.GetValue<string>(), out var id) ? id : Guid.NewGuid(),
                    Source = source,
                    Target = target,
                    CreatedAt = item["createdAt"] is JsonValue date && date.TryGetValue<double>(out var seconds)
                        ? ReferenceDate.AddSeconds(seconds)
                        : ReferenceDate,
                    CreatedFromRecommendation = item["createdFromRecommendation"] is JsonValue flag && flag.TryGetValue<bool>(out var b) && b,
                    MatchesFullToken = item["matchesFullToken"] is JsonValue full && full.TryGetValue<bool>(out var f) ? f : null,
                });
            }
            catch (Exception exception) when (exception is InvalidOperationException or FormatException or JsonException)
            {
                // Mac: `try? JSONDecoder().decode` gives [] for the whole list on any bad element.
                return [];
            }
        }

        return rules;
    }

    public static JsonArray Encode(IEnumerable<CustomAutoReplaceRule> rules)
    {
        var array = new JsonArray();
        foreach (var rule in rules)
        {
            var item = new JsonObject
            {
                ["id"] = rule.Id.ToString().ToUpperInvariant(),
                ["source"] = rule.Source,
                ["target"] = rule.Target,
                ["createdAt"] = (rule.CreatedAt - ReferenceDate).TotalSeconds,
                ["createdFromRecommendation"] = rule.CreatedFromRecommendation,
            };
            if (rule.MatchesFullToken is { } full)
            {
                item["matchesFullToken"] = full;
            }

            array.Add(item);
        }

        return array;
    }
}
