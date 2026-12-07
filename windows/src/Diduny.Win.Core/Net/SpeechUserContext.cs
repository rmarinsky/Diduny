using System.Globalization;
using System.Text.Json.Nodes;
using Diduny.Win.Core.Settings;
using Diduny.Win.Core.Vocabulary;

namespace Diduny.Win.Core.Net;

// Port of: SpeechTranslationTerm (Diduny/Core/Services/SpeechUserContext.swift)
public sealed record SpeechTranslationTerm(string Source, string Target);

// Port of: SpeechUserContext (Diduny/Core/Services/SpeechUserContext.swift)
/// <summary>
/// What the person told Diduny Cloud to expect, sent in the config as <c>user_context</c> (spec 07 section 6.1).
/// Personal words: never write it to a log.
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

    // Port of: SpeechUserContext.current(calendarMeeting:settings:) (spec 12 section 3.5).
    /// <summary>
    /// From Settings: the person's words, then Diduny's built-in names (the protected lexicon), then the linked calendar
    /// meeting's attendee names. With "Use meeting title and attendee names from the calendar" on, the text is
    /// "Meeting: &lt;title&gt;" (not localized). Attendees with only an email give no spoken name.
    /// </summary>
    public static SpeechUserContext Current(SettingsStore settings, ProtectedLexiconMatcher? lexicon = null, Calendar.CalendarMeeting? calendarMeeting = null)
    {
        ArgumentNullException.ThrowIfNull(settings);
        var meeting = settings.SpeechUsesCalendarContext ? calendarMeeting : null;
        IEnumerable<string> attendees = meeting?.Attendees?
            .Select(a => a.Name?.Trim() ?? string.Empty)
            .Where(name => name.Length > 0 && !name.Contains('@', StringComparison.Ordinal))
            ?? [];
        var title = meeting?.Title.Trim();
        return new SpeechUserContext
        {
            Domain = settings.SpeechDomain,
            Text = string.IsNullOrEmpty(title) ? string.Empty : "Meeting: " + title,
            Terms = [.. settings.SpeechVocabularyTerms, .. (lexicon ?? ProtectedLexiconService.Shared).VocabularyHints(null, TermsLimit), .. attendees],
            TranslationTerms = settings.SpeechTranslationTerms,
        };
    }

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
            result["terms"] = ProxyJson.StringArray(terms);
        }

        if (translation)
        {
            var seenSources = new HashSet<string>(StringComparer.Ordinal);
            var pairs = TranslationTerms
                .Select(p => (Source: Clamp(p.Source, ItemLimit), Target: Clamp(p.Target, ItemLimit)))
                .Where(p => p.Source.Length > 0 && p.Target.Length > 0 && seenSources.Add(p.Source.ToLowerInvariant()))
                .Take(TranslationTermsLimit)
                .Select(p => (JsonNode?)new JsonObject { ["source"] = p.Source, ["target"] = p.Target })
                .ToArray();
            if (pairs.Length > 0)
            {
                result["translation_terms"] = new JsonArray(pairs);
            }
        }

        return result.Count == 0 ? null : result;
    }

    /// <summary>Adds <c>user_context</c> to a Diduny Cloud config; a config with <c>translation</c> also gets the glossary.</summary>
    public void Apply(JsonObject config)
    {
        ArgumentNullException.ThrowIfNull(config);
        if (Payload(translation: config.ContainsKey("translation")) is { } payload)
        {
            config["user_context"] = payload;
        }
    }

    /// <summary>Trims, cuts to <paramref name="limit"/> characters (grapheme clusters, as Swift counts), trims again.</summary>
    private static string Clamp(string value, int limit)
    {
        var trimmed = value.Trim();
        var info = new StringInfo(trimmed);
        if (info.LengthInTextElements > limit)
        {
            trimmed = info.SubstringByTextElements(0, limit);
        }

        return trimmed.Trim();
    }
}
