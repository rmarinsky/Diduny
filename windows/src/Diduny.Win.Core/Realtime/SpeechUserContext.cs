using System.Globalization;
using System.Text.Json.Nodes;

namespace Diduny.Win.Core.Realtime;

// Port of: SpeechTranslationTerm (Diduny/Core/Services/SpeechUserContext.swift)
public sealed record SpeechTranslationTerm(string Source, string Target);

// Port of: SpeechUserContext (Diduny/Core/Services/SpeechUserContext.swift), without `current(...)`: the app
// layer builds it from settings (vocabulary, domain, meeting title and attendees).
/// <summary>
/// The person's vocabulary and context, sent in the config as <c>user_context</c>. Personal data: never log it.
/// The limits mirror the backend validation.
/// </summary>
public sealed record SpeechUserContext
{
    public const int DomainLimit = 200;
    public const int TextLimit = 3000;
    public const int ItemLimit = 80;
    public const int TermsLimit = 300;
    public const int TranslationTermsLimit = 200;

    public string Domain { get; init; } = string.Empty;

    public string Text { get; init; } = string.Empty;

    public IReadOnlyList<string> Terms { get; init; } = [];

    public IReadOnlyList<SpeechTranslationTerm> TranslationTerms { get; init; } = [];

    /// <summary>Trimmed, deduplicated and cut to the limits; null when nothing is left. The glossary goes only with translation.</summary>
    public JsonObject? Payload(bool translation)
    {
        var result = new JsonObject();
        var domain = Clamp(Domain, DomainLimit);
        if (domain.Length > 0)
        {
            result["domain"] = domain;
        }

        var text = Clamp(Text, TextLimit);
        if (text.Length > 0)
        {
            result["text"] = text;
        }

        var seen = new HashSet<string>(StringComparer.Ordinal);
        var terms = Terms.Select(t => Clamp(t, ItemLimit))
            .Where(t => t.Length > 0 && seen.Add(t.ToLowerInvariant()))
            .Take(TermsLimit)
            .ToList();
        if (terms.Count > 0)
        {
            result["terms"] = new JsonArray([.. terms.Select(t => (JsonNode)t)]);
        }

        if (translation)
        {
            var seenSources = new HashSet<string>(StringComparer.Ordinal);
            var pairs = TranslationTerms
                .Select(p => (Source: Clamp(p.Source, ItemLimit), Target: Clamp(p.Target, ItemLimit)))
                .Where(p => p.Source.Length > 0 && p.Target.Length > 0 && seenSources.Add(p.Source.ToLowerInvariant()))
                .Take(TranslationTermsLimit)
                .Select(p => (JsonNode)new JsonObject { ["source"] = p.Source, ["target"] = p.Target })
                .ToArray();
            if (pairs.Length > 0)
            {
                result["translation_terms"] = new JsonArray(pairs);
            }
        }

        return result.Count == 0 ? null : result;
    }

    /// <summary>Adds <c>user_context</c> to a config; a config with <c>translation</c> also gets the glossary.</summary>
    public void Apply(JsonObject config)
    {
        if (Payload(config.ContainsKey("translation")) is { } payload)
        {
            config["user_context"] = payload;
        }
    }

    /// <summary>Trim, cut to <paramref name="limit"/> characters (grapheme clusters, as Swift counts), trim again.</summary>
    private static string Clamp(string value, int limit)
    {
        var trimmed = value.Trim();
        var info = new StringInfo(trimmed);
        return info.LengthInTextElements <= limit ? trimmed : info.SubstringByTextElements(0, limit).Trim();
    }
}
