using System.Text.Json;
using System.Text.Json.Nodes;
using Diduny.Win.Core.Settings;
using Diduny.Win.Core.Vocabulary;

namespace Diduny.Win.Core.Agents;

// Port of: AppPreferences (DidunyCLI/AppCommands.swift)
/// <summary>
/// What <c>diduny typing review</c> reads from the app's own files, read-only (spec 15 section 1.2). The Mac reads
/// <c>UserDefaults</c>; Windows reads <c>settings.json</c> as plain JSON and never calls <see cref="SettingsStore.Load"/>,
/// which writes first-run defaults.
/// </summary>
public static class AgentReadOnlyFiles
{
    /// <summary>The saved vocabulary words and replacement rules (from → to).</summary>
    public static (IReadOnlyList<string> Terms, IReadOnlyList<(string From, string To)> Rules) Vocabulary(string settingsFile)
    {
        JsonObject? root;
        try
        {
            root = File.Exists(settingsFile) ? JsonNode.Parse(File.ReadAllBytes(settingsFile)) as JsonObject : null;
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            root = null;
        }

        if (root is null)
        {
            return ([], []);
        }

        IReadOnlyList<string> terms = root[SettingsStore.Keys.SpeechVocabularyTerms] is JsonArray list
            ? [.. list.Select(AgentJson.Text).OfType<string>()]
            : [];
        IReadOnlyList<(string, string)> rules = root[SettingsStore.Keys.TypingCustomReplaceRules] is JsonArray array
            ? [.. CustomAutoReplaceRuleJson.Decode(array).Select(r => (r.Source, r.Target))]
            : [];
        return (terms, rules);
    }

    /// <summary><c>vocabulary_extras.json</c>, or an empty one.</summary>
    public static VocabularyExtras Extras(string directory) => VocabularyStore.ReadExtras(directory) ?? new VocabularyExtras();
}
