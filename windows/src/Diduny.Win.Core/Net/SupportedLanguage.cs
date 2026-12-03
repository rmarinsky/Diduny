namespace Diduny.Win.Core.Net;

// Port of: SupportedLanguage.cloudLanguages and normalizedCode (Diduny/Core/Models/SupportedLanguage.swift),
// SettingsStorage.normalizedLanguageCodes (Diduny/Core/Storage/SettingsStorage.swift)
/// <summary>The 60 Diduny Cloud languages and the code normalization the cloud configs use.</summary>
public static class SupportedLanguage
{
    public static readonly IReadOnlyList<string> CloudLanguageCodes =
    [
        "af", "sq", "ar", "az", "eu", "be", "bn", "bs", "bg", "ca", "zh", "hr", "cs", "da", "nl", "en", "et", "fi", "fr", "gl",
        "de", "el", "gu", "he", "hi", "hu", "id", "it", "ja", "kn", "kk", "ko", "lv", "lt", "mk", "ms", "ml", "mr", "no", "fa",
        "pl", "pt", "pa", "ro", "ru", "sr", "sk", "sl", "es", "sw", "sv", "tl", "ta", "te", "th", "tr", "uk", "ur", "vi", "cy",
    ];

    /// <summary>SettingsStorage.defaultTranslationTargets.</summary>
    public static readonly IReadOnlyList<string> DefaultTranslationTargets = ["uk", "en"];

    private static readonly HashSet<string> CloudSet = new(CloudLanguageCodes, StringComparer.Ordinal);

    private static readonly Dictionary<string, string> Aliases = new(StringComparer.Ordinal)
    {
        ["ua"] = "uk",
        ["iw"] = "he",
        ["in"] = "id",
        ["nb"] = "no",
        ["nn"] = "no",
        ["cmn"] = "zh",
        ["yue"] = "zh",
    };

    /// <summary>Lowercase, region dropped (<c>uk-UA</c> → <c>uk</c>), aliases mapped; null when not a cloud language.</summary>
    public static string? NormalizedCode(string? code, bool allowAuto = false)
    {
        if (code is null)
        {
            return null;
        }

        var trimmed = code.Trim().ToLowerInvariant().Replace('_', '-');
        if (trimmed.Length == 0)
        {
            return null;
        }

        if (allowAuto && trimmed == "auto")
        {
            return trimmed;
        }

        var languageCode = trimmed.Split('-')[0];
        var normalized = Aliases.GetValueOrDefault(languageCode, languageCode);
        return CloudSet.Contains(normalized) ? normalized : null;
    }

    /// <summary>Normalized, deduplicated in order; <paramref name="fallback"/> (uk, en) when nothing is left.</summary>
    public static IReadOnlyList<string> NormalizedCodes(IEnumerable<string> codes, bool allowAuto = false, IReadOnlyList<string>? fallback = null)
    {
        ArgumentNullException.ThrowIfNull(codes);
        var result = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var code in codes)
        {
            if (NormalizedCode(code, allowAuto) is { } normalized && seen.Add(normalized))
            {
                result.Add(normalized);
            }
        }

        return result.Count == 0 ? fallback ?? DefaultTranslationTargets : result;
    }
}
