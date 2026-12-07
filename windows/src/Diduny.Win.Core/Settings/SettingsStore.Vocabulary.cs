using System.Text.Json.Nodes;
using Diduny.Win.Core.Net;

namespace Diduny.Win.Core.Settings;

// Port of: SettingsStorage+SpeechContext (Diduny/Core/Storage/SettingsStorage+SpeechContext.swift).
/// <summary>Vocabulary: what Diduny Cloud receives as <c>user_context</c>. Personal words: never logged.</summary>
public sealed partial class SettingsStore
{
    /// <summary>Words and names the engine should expect, in the person's order.</summary>
    public IReadOnlyList<string> SpeechVocabularyTerms
    {
        get => GetStringArray(Keys.SpeechVocabularyTerms) ?? [];
        set => SetStringArray(Keys.SpeechVocabularyTerms, value);
    }

    /// <summary>What the person usually talks about. Empty leaves the backend default.</summary>
    public string SpeechDomain
    {
        get => GetString(Keys.SpeechDomain) ?? string.Empty;
        set => Set(Keys.SpeechDomain, value);
    }

    /// <summary>Source → target pairs, sent only with translation requests.</summary>
    public IReadOnlyList<SpeechTranslationTerm> SpeechTranslationTerms
    {
        get => GetNode(Keys.SpeechTranslationTerms) is JsonArray array
            ? [.. array.OfType<JsonObject>()
                .Select(item => (Source: JsonText(item["source"]), Target: JsonText(item["target"])))
                .Where(item => item.Source is not null && item.Target is not null)
                .Select(item => new SpeechTranslationTerm(item.Source!, item.Target!))]
            : [];
        set => SetNode(Keys.SpeechTranslationTerms, new JsonArray([.. value.Select(t => (JsonNode)new JsonObject { ["source"] = t.Source, ["target"] = t.Target })]));
    }

    /// <summary>The linked calendar meeting's title and attendee names go into <c>user_context</c> (spec 12 section 3.5).</summary>
    public bool SpeechUsesCalendarContext
    {
        get => GetBool(Keys.SpeechUsesCalendarContext) ?? true;
        set => Set(Keys.SpeechUsesCalendarContext, value);
    }

    private static string? JsonText(JsonNode? node) => node is JsonValue value && value.TryGetValue<string>(out var text) ? text : null;

    public static partial class Keys
    {
        public const string SpeechVocabularyTerms = "speechVocabularyTerms";
        public const string SpeechDomain = "speechDomain";
        public const string SpeechTranslationTerms = "speechTranslationTerms";
        public const string SpeechUsesCalendarContext = "speechUsesCalendarContext";
    }
}
