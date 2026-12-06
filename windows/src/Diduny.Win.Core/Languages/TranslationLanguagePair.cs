using System.Text.Json.Nodes;
using Diduny.Win.Core.Net;

namespace Diduny.Win.Core.Languages;

// Port of: TranslationLanguagePair (Diduny/Core/Models/SupportedLanguage.swift, YourLanguages.swift extension)
// Not ported: fullName(locale:). Language names are UI text; the settings pages take them from Strings.
/// <summary>A two-way translation pair. Codes are normalized Cloud codes; A and B always differ.</summary>
public sealed record TranslationLanguagePair
{
    /// <summary>Ukrainian to English (<c>uk-en</c>).</summary>
    public static readonly TranslationLanguagePair DefaultPair = new("uk", "en");

    /// <summary>Normalizes both codes (unknown A reads as en, unknown B as uk; B equal to A becomes the other of en/uk).
    /// An empty <paramref name="id"/> becomes <c>&lt;a&gt;-&lt;b&gt;</c>.</summary>
    public TranslationLanguagePair(string languageA, string languageB, string? id = null)
    {
        var normalizedA = SupportedLanguage.NormalizedCode(languageA) ?? "en";
        var normalizedB = SupportedLanguage.NormalizedCode(languageB) ?? "uk";
        LanguageA = normalizedA;
        LanguageB = normalizedB == normalizedA ? FallbackLanguage(normalizedA) : normalizedB;
        var trimmed = id?.Trim();
        Id = string.IsNullOrEmpty(trimmed) ? $"{LanguageA}-{LanguageB}" : trimmed;
    }

    /// <summary>Codable decoding: the stored fields as they are, no normalization (as Swift's synthesized init(from:)).</summary>
    private TranslationLanguagePair(string id, string languageA, string languageB, bool raw)
    {
        _ = raw;
        Id = id;
        LanguageA = languageA;
        LanguageB = languageB;
    }

    public string Id { get; }

    public string LanguageA { get; }

    public string LanguageB { get; }

    public IReadOnlyList<string> Codes => [LanguageA, LanguageB];

    /// <summary>"EN ⇄ UK".</summary>
    public string DisplayLabel => $"{LanguageA.ToUpperInvariant()} ⇄ {LanguageB.ToUpperInvariant()}";

    /// <summary>"EN → UK".</summary>
    public string OneWayDisplayLabel => $"{LanguageA.ToUpperInvariant()} → {LanguageB.ToUpperInvariant()}";

    /// <summary>Field value, "EN ↔ UK".</summary>
    public string ShortLabel => $"{LanguageA.ToUpperInvariant()} ↔ {LanguageB.ToUpperInvariant()}";

    public bool Contains(string? languageCode) =>
        SupportedLanguage.NormalizedCode(languageCode) is { } normalized && (LanguageA == normalized || LanguageB == normalized);

    /// <summary>The other language of the pair; null when <paramref name="languageCode"/> is not in it.</summary>
    public string? Opposite(string? languageCode)
    {
        if (SupportedLanguage.NormalizedCode(languageCode) is not { } normalized)
        {
            return null;
        }

        return normalized == LanguageA ? LanguageB : normalized == LanguageB ? LanguageA : null;
    }

    /// <summary>The same two languages, in either direction.</summary>
    public bool HasSameLanguages(TranslationLanguagePair other)
    {
        ArgumentNullException.ThrowIfNull(other);
        return (LanguageA == other.LanguageA && LanguageB == other.LanguageB) || (LanguageA == other.LanguageB && LanguageB == other.LanguageA);
    }

    /// <summary>The settings.json shape: <c>{"id", "languageA", "languageB"}</c> (spec 08 section 9).</summary>
    public JsonObject ToJson() => new() { ["id"] = Id, ["languageA"] = LanguageA, ["languageB"] = LanguageB };

    /// <summary>Decodes a stored list; null when the value is not a list of complete pairs (Swift: the decode fails).</summary>
    public static IReadOnlyList<TranslationLanguagePair>? FromJson(JsonNode? node)
    {
        if (node is not JsonArray array)
        {
            return null;
        }

        var pairs = new List<TranslationLanguagePair>();
        foreach (var item in array)
        {
            if (item is not JsonObject obj
                || Text(obj["id"]) is not { } id || Text(obj["languageA"]) is not { } a || Text(obj["languageB"]) is not { } b)
            {
                return null;
            }

            pairs.Add(new TranslationLanguagePair(id, a, b, raw: true));
        }

        return pairs;
    }

    private static string? Text(JsonNode? node) => node is JsonValue value && value.TryGetValue<string>(out var text) ? text : null;

    private static string FallbackLanguage(string opposite) => opposite == "en" ? "uk" : "en";
}
