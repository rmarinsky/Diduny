using System.Text.Json.Nodes;
using Diduny.Win.Core.Languages;
using Diduny.Win.Core.Net;

namespace Diduny.Win.Core.Settings;

// Port of: SettingsStorage+Languages (Diduny/Core/Storage/SettingsStorage+Languages.swift), the translation language
// part of SettingsStorage (Diduny/Core/Storage/SettingsStorage.swift, "Speech Languages" and "Translation Languages")
// and SettingsStorage+ModeDefaults (Diduny/Core/Storage/SettingsStorage+ModeDefaults.swift).
// Windows is a fresh install: there is no Mac settings migration (SettingsMigration.migrateLanguages and the
// keyboard-layout seed of Your languages are not ported). The read-time derivation of unset values is kept.
public sealed partial class SettingsStore
{
    /// <summary>"Stop after silence" range of dictation and voice translation, seconds.</summary>
    public const double DictationSilenceAutoStopMinSeconds = 1;

    public const double DictationSilenceAutoStopMaxSeconds = 10;

    private static readonly IReadOnlyList<string> DefaultSpeechLanguageHints = ["en", "uk"];

    // MARK: Speech languages

    /// <summary>Legacy "favorite languages"; Your languages derive from it while no pair is stored.</summary>
    public IReadOnlyList<string> FavoriteLanguages
    {
        get => SupportedLanguage.NormalizedCodes(GetStringArray(Keys.FavoriteLanguages) ?? ["en", "uk"], fallback: DefaultSpeechLanguageHints);
        set => SetStringArray(Keys.FavoriteLanguages, SupportedLanguage.NormalizedCodes(value, fallback: DefaultSpeechLanguageHints));
    }

    public IReadOnlyList<string> ManualSpeechLanguageHints
    {
        get => GetStringArray(Keys.ManualSpeechLanguageHints) is { } stored
            ? SupportedLanguage.NormalizedCodes(stored, fallback: [])
            : FavoriteLanguages;
        set => SetStringArray(Keys.ManualSpeechLanguageHints, SupportedLanguage.NormalizedCodes(value, fallback: []));
    }

    /// <summary>The hints every engine gets: Your languages, in the person's order.</summary>
    public IReadOnlyList<string> SpeechLanguageHints => YourLanguages;

    // MARK: Your languages, the one default target and the one pair

    /// <summary>Ordered codes; may hold codes outside the 60 Cloud languages. A saved empty list stays empty (no hint,
    /// engines detect); pairs and the target then use the derivation.</summary>
    public IReadOnlyList<string> YourLanguages
    {
        get => GetStringArray(Keys.YourLanguages) is { Count: 0 } ? [] : YourLanguagesValue.Codes;
        set => SetStringArray(Keys.YourLanguages, Languages.YourLanguages.Create(value)?.Codes ?? []);
    }

    /// <summary>"Translate into, by default": one of Your languages. Setting a language outside the list adds it; an
    /// invalid code is ignored.</summary>
    public string DefaultTranslationTargetLanguage
    {
        get => YourLanguagesValue.Target(GetString(Keys.DefaultTranslationTargetLanguage), DefaultTranslationPairForDerivation());
        set
        {
            if (SupportedLanguage.NormalizedCode(value) is not { } language)
            {
                return;
            }

            if (!YourLanguages.Contains(language))
            {
                YourLanguages = [.. YourLanguages, language];
            }

            Set(Keys.DefaultTranslationTargetLanguage, language);
        }
    }

    /// <summary>Every pair of Your languages, for the Between and "Pair for both directions" menus.</summary>
    public IReadOnlyList<TranslationLanguagePair> OfferedTranslationPairs =>
        YourLanguagesValue.OfferedPairs([.. TranslationLanguagePairs, DefaultTranslationLanguagePair]);

    /// <summary>"Pair for both directions": Translate in place, Modes, Languages, Shortcuts. Null while Your languages
    /// has fewer than two languages Diduny Cloud translates.</summary>
    public TranslationLanguagePair? TranslationPair => YourLanguagesValue.Pair(DefaultTranslationLanguagePair, TranslationLanguagePairs);

    /// <summary>Makes <paramref name="pair"/> the one pair. A pair not stored yet is added; a stored pair with the same
    /// two languages is selected instead. Your languages get the pair's languages first.</summary>
    public void SelectTranslationPair(TranslationLanguagePair pair)
    {
        ArgumentNullException.ThrowIfNull(pair);
        var stored = TranslationLanguagePairs;
        var selected = stored.FirstOrDefault(p => p.HasSameLanguages(pair)) ?? pair;
        YourLanguages = [.. YourLanguages, .. selected.Codes];
        if (!stored.Contains(selected))
        {
            TranslationLanguagePairs = [.. stored, selected];
        }

        DefaultTranslationLanguagePairId = selected.Id;
    }

    private YourLanguages YourLanguagesValue
    {
        get
        {
            if (GetStringArray(Keys.YourLanguages) is { } raw && Languages.YourLanguages.Create(raw) is { } stored)
            {
                return stored;
            }

            var pairs = StoredTranslationPairsForDerivation();
            return Languages.YourLanguages.Derived(
                pairs,
                SupportedLanguage.NormalizedCodes(GetStringArray(Keys.FavoriteLanguages) ?? Languages.YourLanguages.DefaultCodes, fallback: Languages.YourLanguages.DefaultCodes),
                DefaultTranslationPair(pairs ?? [TranslationLanguagePair.DefaultPair]));
        }
    }

    private TranslationLanguagePair DefaultTranslationPairForDerivation() =>
        DefaultTranslationPair(StoredTranslationPairsForDerivation() ?? [TranslationLanguagePair.DefaultPair]);

    /// <summary>The stored pairs, or null when neither the pair list nor the legacy single pair keys are stored.</summary>
    private List<TranslationLanguagePair>? StoredTranslationPairsForDerivation()
    {
        if (!Has(Keys.TranslationLanguagePairs) && !Has(Keys.TranslationLanguageA) && !Has(Keys.TranslationLanguageB))
        {
            return null;
        }

        if (TranslationLanguagePair.FromJson(GetNode(Keys.TranslationLanguagePairs)) is { } decoded)
        {
            var seen = new HashSet<string>(StringComparer.Ordinal);
            var sanitized = decoded.Where(p => p.LanguageA != p.LanguageB && seen.Add(SortedKey(p))).ToList();
            if (sanitized.Count > 0)
            {
                return sanitized;
            }
        }

        return [new TranslationLanguagePair(GetString(Keys.TranslationLanguageA) ?? "en", GetString(Keys.TranslationLanguageB) ?? "uk")];
    }

    private TranslationLanguagePair DefaultTranslationPair(List<TranslationLanguagePair> pairs)
    {
        var storedId = GetString(Keys.DefaultTranslationLanguagePairId);
        return pairs.FirstOrDefault(p => p.Id == storedId) ?? (pairs.Count > 0 ? pairs[0] : TranslationLanguagePair.DefaultPair);
    }

    // MARK: Translation pairs

    private string TranslationLanguageA => SupportedLanguage.NormalizedCode(GetString(Keys.TranslationLanguageA)) ?? "en";

    private string TranslationLanguageB => SupportedLanguage.NormalizedCode(GetString(Keys.TranslationLanguageB)) ?? "uk";

    /// <summary>The stored two-way pairs; unset, the default pair (Ukrainian to English). Writing an empty list stores
    /// the default pair.</summary>
    public IReadOnlyList<TranslationLanguagePair> TranslationLanguagePairs
    {
        get
        {
            if (TranslationLanguagePair.FromJson(GetNode(Keys.TranslationLanguagePairs)) is { } decoded
                && SanitizedTranslationPairs(decoded) is { Count: > 0 } sanitized)
            {
                return sanitized;
            }

            if (!Has(Keys.TranslationLanguageA) && !Has(Keys.TranslationLanguageB))
            {
                return [TranslationLanguagePair.DefaultPair];
            }

            return SanitizedTranslationPairs([new TranslationLanguagePair(TranslationLanguageA, TranslationLanguageB)]);
        }

        set
        {
            ArgumentNullException.ThrowIfNull(value);
            var sanitized = SanitizedTranslationPairs(value);
            List<TranslationLanguagePair> pairsToStore = sanitized.Count == 0 ? [TranslationLanguagePair.DefaultPair] : sanitized;
            SetNode(Keys.TranslationLanguagePairs, new JsonArray([.. pairsToStore.Select(p => (JsonNode)p.ToJson())]));
            var defaultId = DefaultTranslationLanguagePairId;
            if (!pairsToStore.Any(p => p.Id == defaultId))
            {
                DefaultTranslationLanguagePairId = pairsToStore[0].Id;
            }

            if (LastUsedTranslationLanguagePairId is { } lastId && !pairsToStore.Any(p => p.Id == lastId))
            {
                LastUsedTranslationLanguagePairId = null;
            }
        }
    }

    /// <summary>The id of the default pair; an id not among the stored pairs is ignored.</summary>
    public string DefaultTranslationLanguagePairId
    {
        get
        {
            var pairs = TranslationLanguagePairs;
            var stored = GetString(Keys.DefaultTranslationLanguagePairId);
            if (stored is not null && pairs.Any(p => p.Id == stored))
            {
                return stored;
            }

            return pairs.Count > 0 ? pairs[0].Id : TranslationLanguagePair.DefaultPair.Id;
        }

        set
        {
            if (TranslationLanguagePairs.Any(p => p.Id == value))
            {
                Set(Keys.DefaultTranslationLanguagePairId, value);
            }
        }
    }

    public string? LastUsedTranslationLanguagePairId
    {
        get => GetString(Keys.LastUsedTranslationLanguagePairId) is { } stored && TranslationLanguagePairs.Any(p => p.Id == stored) ? stored : null;
        set => Set(Keys.LastUsedTranslationLanguagePairId, value is not null && TranslationLanguagePairs.Any(p => p.Id == value) ? value : null);
    }

    public TranslationLanguagePair DefaultTranslationLanguagePair
    {
        get
        {
            var pairs = TranslationLanguagePairs;
            var id = DefaultTranslationLanguagePairId;
            return pairs.FirstOrDefault(p => p.Id == id) ?? (pairs.Count > 0 ? pairs[0] : TranslationLanguagePair.DefaultPair);
        }
    }

    /// <summary>The pair for the current keyboard language: the only stored pair that has it; with several, the default
    /// pair, then the last used, then the first; none, the default pair. Core cannot read the keyboard: the caller passes
    /// the language of the foreground window's layout (for example <c>en-US</c>).</summary>
    public TranslationLanguagePair ResolveTranslationLanguagePair(string? currentKeyboardLanguage)
    {
        var pairs = TranslationLanguagePairs;
        if (pairs.Count == 0)
        {
            return TranslationLanguagePair.DefaultPair;
        }

        if (SupportedLanguage.NormalizedCode(currentKeyboardLanguage) is { } keyboard)
        {
            var matching = pairs.Where(p => p.Contains(keyboard)).ToList();
            if (matching.Count == 1)
            {
                return matching[0];
            }

            if (matching.Count > 1)
            {
                var defaultId = DefaultTranslationLanguagePairId;
                if (matching.FirstOrDefault(p => p.Id == defaultId) is { } defaultPair)
                {
                    return defaultPair;
                }

                var lastId = LastUsedTranslationLanguagePairId;
                if (lastId is not null && matching.FirstOrDefault(p => p.Id == lastId) is { } lastPair)
                {
                    return lastPair;
                }

                return matching[0];
            }
        }

        return DefaultTranslationLanguagePair;
    }

    /// <summary>Speech hints for a translation: Your languages, then the pair's two languages.</summary>
    public IReadOnlyList<string> TranslationLanguageHints(TranslationLanguagePair pair)
    {
        ArgumentNullException.ThrowIfNull(pair);
        return SupportedLanguage.NormalizedCodes([.. SpeechLanguageHints, .. pair.Codes], fallback: pair.Codes);
    }

    // MARK: One-way targets (legacy shortlist; the Translate window falls back to it)

    public IReadOnlyList<string> TranslationTargetLanguages
    {
        get
        {
            if (GetStringArray(Keys.TranslationTargetLanguages) is { } stored)
            {
                var normalized = SupportedLanguage.NormalizedCodes(stored, fallback: []);
                return normalized.Count == 0 ? SupportedLanguage.DefaultTranslationTargets : normalized;
            }

            return SupportedLanguage.NormalizedCodes([.. TranslationLanguagePairs.SelectMany(p => p.Codes), .. ManualSpeechLanguageHints]);
        }

        set
        {
            var normalized = SupportedLanguage.NormalizedCodes(value, fallback: []);
            SetStringArray(Keys.TranslationTargetLanguages, normalized.Count == 0 ? SupportedLanguage.DefaultTranslationTargets : normalized);
        }
    }

    public string VoiceTranslationTargetLanguage
    {
        get => SupportedLanguage.NormalizedCode(GetString(Keys.VoiceTranslationTargetLanguage)) is { } stored && TranslationTargetLanguages.Contains(stored)
            ? stored
            : DefaultTranslationLanguagePair.LanguageB;
        set => SetTranslationTargetLanguage(value, Keys.VoiceTranslationTargetLanguage);
    }

    /// <summary>Translate window source; "auto" (detect) by default and for an unknown code.</summary>
    public string TextTranslationSourceLanguage
    {
        get => SupportedLanguage.NormalizedCode(GetString(Keys.TextTranslationSourceLanguage), allowAuto: true) ?? "auto";
        set => Set(Keys.TextTranslationSourceLanguage, SupportedLanguage.NormalizedCode(value, allowAuto: true) ?? "auto");
    }

    /// <summary>Translate window target: the last used while it is a target, else <see cref="VoiceTranslationTargetLanguage"/>.</summary>
    public string TextTranslationTargetLanguage
    {
        get => SupportedLanguage.NormalizedCode(GetString(Keys.TextTranslationTargetLanguage)) is { } stored && TranslationTargetLanguages.Contains(stored)
            ? stored
            : VoiceTranslationTargetLanguage;
        set => SetTranslationTargetLanguage(value, Keys.TextTranslationTargetLanguage);
    }

    private void SetTranslationTargetLanguage(string rawValue, string key)
    {
        if (SupportedLanguage.NormalizedCode(rawValue) is not { } language)
        {
            return;
        }

        var targets = TranslationTargetLanguages;
        if (!targets.Contains(language))
        {
            TranslationTargetLanguages = [.. targets, language];
        }

        Set(key, language);
    }

    // MARK: Mode defaults

    /// <summary>Voice translation "Into"; null = follow <see cref="DefaultTranslationTargetLanguage"/>.</summary>
    public string? DictationTranslationTargetLanguage
    {
        get => GetString(Keys.DictationTranslationTargetLanguage);
        set => Set(Keys.DictationTranslationTargetLanguage, value);
    }

    public string EffectiveDictationTranslationTargetLanguage => DictationTranslationTargetLanguage ?? DefaultTranslationTargetLanguage;

    /// <summary>Voice dictation "Stop after silence"; default on.</summary>
    public bool DictationSilenceAutoStopEnabled
    {
        get => GetBool(Keys.DictationSilenceAutoStopEnabled) ?? true;
        set => Set(Keys.DictationSilenceAutoStopEnabled, value);
    }

    /// <summary>Default 5 s, clamped to 1...10.</summary>
    public double DictationSilenceAutoStopSeconds
    {
        get => ClampSilence(GetDouble(Keys.DictationSilenceAutoStopSeconds) ?? 5);
        set => Set(Keys.DictationSilenceAutoStopSeconds, ClampSilence(value));
    }

    /// <summary>Voice translation's own value; unset reads the dictation value.</summary>
    public bool TranslationSilenceAutoStopEnabled
    {
        get => GetBool(Keys.TranslationSilenceAutoStopEnabled) ?? DictationSilenceAutoStopEnabled;
        set => Set(Keys.TranslationSilenceAutoStopEnabled, value);
    }

    /// <summary>Voice translation's own value, clamped to 1...10; unset reads the dictation value.</summary>
    public double TranslationSilenceAutoStopSeconds
    {
        get => GetDouble(Keys.TranslationSilenceAutoStopSeconds) is { } stored ? ClampSilence(stored) : DictationSilenceAutoStopSeconds;
        set => Set(Keys.TranslationSilenceAutoStopSeconds, ClampSilence(value));
    }

    private static double ClampSilence(double value) => Math.Clamp(value, DictationSilenceAutoStopMinSeconds, DictationSilenceAutoStopMaxSeconds);

    private static List<TranslationLanguagePair> SanitizedTranslationPairs(IEnumerable<TranslationLanguagePair> pairs)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        return [.. pairs.Where(p => p.LanguageA != p.LanguageB && seen.Add(SortedKey(p)))];
    }

    private static string SortedKey(TranslationLanguagePair pair) =>
        string.CompareOrdinal(pair.LanguageA, pair.LanguageB) <= 0 ? $"{pair.LanguageA}-{pair.LanguageB}" : $"{pair.LanguageB}-{pair.LanguageA}";

    // MARK: JSON helpers for lists

    private bool Has(string key)
    {
        lock (gate)
        {
            return root.ContainsKey(key);
        }
    }

    private JsonNode? GetNode(string key)
    {
        lock (gate)
        {
            return root[key]?.DeepClone();
        }
    }

    /// <summary>A string list; null when the key is missing or not a list of strings.</summary>
    public IReadOnlyList<string>? GetStringArray(string key)
    {
        if (GetNode(key) is not JsonArray array)
        {
            return null;
        }

        var result = new List<string>(array.Count);
        foreach (var item in array)
        {
            if (item is not JsonValue value || !value.TryGetValue<string>(out var text))
            {
                return null;
            }

            result.Add(text);
        }

        return result;
    }

    public void SetStringArray(string key, IEnumerable<string>? values) =>
        SetNode(key, values is null ? null : ProxyJson.StringArray(values));

    private void SetNode(string key, JsonNode? node)
    {
        lock (gate)
        {
            if (node is null)
            {
                root.Remove(key);
            }
            else
            {
                root[key] = node;
            }

            Save();
        }

        Changed?.Invoke(key);
    }

    public static partial class Keys
    {
        public const string FavoriteLanguages = "favoriteLanguages";
        public const string ManualSpeechLanguageHints = "manualSpeechLanguageHints";
        public const string YourLanguages = "yourLanguages";
        public const string DefaultTranslationTargetLanguage = "defaultTranslationTargetLanguage";
        public const string TranslationLanguagePairs = "translationLanguagePairs";
        public const string TranslationLanguageA = "translationLanguageA";
        public const string TranslationLanguageB = "translationLanguageB";
        public const string DefaultTranslationLanguagePairId = "defaultTranslationLanguagePairID";
        public const string LastUsedTranslationLanguagePairId = "lastUsedTranslationLanguagePairID";
        public const string TranslationTargetLanguages = "translationTargetLanguages";
        public const string VoiceTranslationTargetLanguage = "voiceTranslationTargetLanguage";
        public const string TextTranslationSourceLanguage = "textTranslationSourceLanguage";
        public const string TextTranslationTargetLanguage = "textTranslationTargetLanguage";
        public const string DictationTranslationTargetLanguage = "dictationTranslationTargetLanguage";
        public const string DictationSilenceAutoStopEnabled = "dictationSilenceAutoStopEnabled";
        public const string DictationSilenceAutoStopSeconds = "dictationSilenceAutoStopSeconds";
        public const string TranslationSilenceAutoStopEnabled = "translationSilenceAutoStopEnabled";
        public const string TranslationSilenceAutoStopSeconds = "translationSilenceAutoStopSeconds";
    }
}
