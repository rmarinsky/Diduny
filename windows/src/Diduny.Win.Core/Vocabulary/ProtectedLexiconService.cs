using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace Diduny.Win.Core.Vocabulary;

// Port of: ProtectedLexiconAction (Diduny/Core/Services/ProtectedLexiconService.swift)
[JsonConverter(typeof(JsonStringEnumConverter<ProtectedLexiconAction>))]
public enum ProtectedLexiconAction
{
    [JsonStringEnumMemberName("protectSource")]
    ProtectSource,

    [JsonStringEnumMemberName("boostCandidate")]
    BoostCandidate,

    [JsonStringEnumMemberName("preserveCasing")]
    PreserveCasing,

    [JsonStringEnumMemberName("didunyVocabularyHint")]
    DidunyVocabularyHint,

    [JsonStringEnumMemberName("didunyPostprocess")]
    DidunyPostprocess,

    [JsonStringEnumMemberName("grammarPredictionHint")]
    GrammarPredictionHint,

    [JsonStringEnumMemberName("spellingPredictionHint")]
    SpellingPredictionHint,
}

// Port of: ProtectedLexiconEntry (Diduny/Core/Services/ProtectedLexiconService.swift)
public sealed record ProtectedLexiconEntry(
    [property: JsonPropertyName("id")] string Id,
    [property: JsonPropertyName("canonical")] string Canonical,
    [property: JsonPropertyName("aliases")] IReadOnlyList<string> Aliases,
    [property: JsonPropertyName("actions")] IReadOnlyList<ProtectedLexiconAction> Actions,
    [property: JsonPropertyName("languages")] IReadOnlyList<string> Languages,
    [property: JsonPropertyName("confidence")] double Confidence);

// Port of: ProtectedLexiconService (Diduny/Core/Services/ProtectedLexiconService.swift)
/// <summary>
/// Names Diduny keeps spelled right: 13 built-in entries plus the packs in <see cref="DefaultPacksDirectory"/> (read
/// only; a pack entry with the same id replaces the built-in one). No setting, no UI.
/// </summary>
public static class ProtectedLexiconService
{
    public static IReadOnlyList<ProtectedLexiconEntry> BuiltInEntries { get; } =
    [
        Entry("brand.payoneer", "Payoneer", ["pay one ear", "payoneer"]),
        Entry("brand.github", "GitHub", ["git hub", "github"]),
        Entry("brand.openai", "OpenAI", ["open ai", "openai"]),
        Entry("product.chatgpt", "ChatGPT", ["chat gpt", "chatgpt"]),
        Entry("product.swiftui", "SwiftUI", ["swift ui", "swiftui"]),
        Entry("product.appkit", "AppKit", ["app kit", "appkit"]),
        Entry("product.uikit", "UIKit", ["ui kit", "uikit"]),
        Entry("product.xcode", "Xcode", ["x code", "xcode"]),
        Entry("product.vscode", "VS Code", ["vs code", "visual studio code", "vscode"]),
        Entry("brand.wayforpay", "WayForPay", ["way for pay", "wayforpay"]),
        Entry("brand.liqpay", "LiqPay", ["liq pay", "liqpay"]),
        Entry("brand.figma", "Figma", ["figma"]),
        Entry("brand.cursor", "Cursor", ["cursor"]),
    ];

    /// <summary><c>%LOCALAPPDATA%\Diduny\ProtectedLexicon\Packs</c>: a fixed folder for every channel, like the models.</summary>
    public static string DefaultPacksDirectory { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Diduny", "ProtectedLexicon", "Packs");

    private static readonly Lazy<ProtectedLexiconMatcher> SharedMatcher = new(() => new(LoadEntries(DefaultPacksDirectory)));

    public static ProtectedLexiconMatcher Shared => SharedMatcher.Value;

    /// <summary>Built-in entries, then each pack's entries; a later entry with the same id replaces an earlier one in place.</summary>
    /// <param name="readPacks">The JSON text of each <c>*.json</c> pack; default reads <paramref name="packsDirectory"/>.</param>
    public static IReadOnlyList<ProtectedLexiconEntry> LoadEntries(string packsDirectory, Func<string, IEnumerable<string>>? readPacks = null)
    {
        var cached = (readPacks ?? ReadPackFiles)(packsDirectory).SelectMany(DecodePack).ToList();
        if (cached.Count == 0)
        {
            return BuiltInEntries;
        }

        var index = new Dictionary<string, ProtectedLexiconEntry>(StringComparer.Ordinal);
        var order = new List<string>();
        foreach (var entry in BuiltInEntries.Concat(cached))
        {
            if (!index.ContainsKey(entry.Id))
            {
                order.Add(entry.Id);
            }

            index[entry.Id] = entry;
        }

        return [.. order.Select(id => index[id])];
    }

    private static IEnumerable<string> ReadPackFiles(string directory)
    {
        string[] files;
        try
        {
            files = Directory.Exists(directory) ? Directory.GetFiles(directory, "*.json") : [];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            yield break;
        }

        foreach (var file in files)
        {
            string? text = null;
            try
            {
                text = File.ReadAllText(file);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
            }

            if (text is not null)
            {
                yield return text;
            }
        }
    }

    private static IReadOnlyList<ProtectedLexiconEntry> DecodePack(string json)
    {
        try
        {
            return JsonSerializer.Deserialize<Pack>(json)?.Entries ?? [];
        }
        catch (JsonException)
        {
            return [];
        }
    }

    private static ProtectedLexiconEntry Entry(string id, string canonical, IReadOnlyList<string> aliases, double confidence = 0.96) =>
        new(
            id,
            canonical,
            aliases,
            [
                ProtectedLexiconAction.DidunyVocabularyHint,
                ProtectedLexiconAction.DidunyPostprocess,
                ProtectedLexiconAction.GrammarPredictionHint,
                ProtectedLexiconAction.SpellingPredictionHint,
                ProtectedLexiconAction.PreserveCasing,
            ],
            ["en", "uk"],
            confidence);

    private sealed record Pack([property: JsonPropertyName("entries")] IReadOnlyList<ProtectedLexiconEntry> Entries);
}

// Port of: ProtectedLexiconMatcher (Diduny/Core/Services/ProtectedLexiconService.swift)
public sealed class ProtectedLexiconMatcher(IReadOnlyList<ProtectedLexiconEntry> entries)
{
    /// <summary>Canonical names for <c>user_context.terms</c> and the Whisper prompt, the most confident first.</summary>
    public IReadOnlyList<string> VocabularyHints(string? language, int limit)
    {
        var requested = new HashSet<string>(new[] { language, "en", "uk" }.OfType<string>().Select(l => l.ToLowerInvariant()));
        return [.. entries
            .Where(e => e.Actions.Contains(ProtectedLexiconAction.DidunyVocabularyHint))
            .Where(e => requested.Count == 0 || e.Languages.Any(l => requested.Contains(l.ToLowerInvariant())))
            .OrderByDescending(e => e.Confidence)
            .ThenBy(e => e.Canonical, StringComparer.CurrentCultureIgnoreCase)
            .Take(limit)
            .Select(e => e.Canonical)];
    }

    /// <summary>Replaces only multi-word aliases, case-insensitive, on word boundaries, with the canonical spelling.</summary>
    public string PostprocessTranscript(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var result = text;
        foreach (var entry in entries.Where(e => e.Actions.Contains(ProtectedLexiconAction.DidunyPostprocess)))
        {
            foreach (var alias in entry.Aliases.Where(a => a.Contains(' ', StringComparison.Ordinal)))
            {
                result = ReplacePhrase(alias, entry.Canonical, result);
            }
        }

        return result;
    }

    private static string ReplacePhrase(string phrase, string replacement, string text)
    {
        var escaped = Regex.Escape(phrase).Replace("\\ ", "\\s+", StringComparison.Ordinal);
        var pattern = @"(?<![\p{L}\p{N}])" + escaped + @"(?![\p{L}\p{N}])";
        return Regex.Replace(text, pattern, replacement.Replace("$", "$$", StringComparison.Ordinal), RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    }
}

// Port of: ProtectedLexiconPromptBuilder (Diduny/Core/Services/ProtectedLexiconService.swift)
public static class ProtectedLexiconPromptBuilder
{
    public const int HintLimit = 32;

    /// <summary>The Whisper prompt: the user prompt, then "Use exact spelling…" with at most 32 names, newest user
    /// terms first, then the lexicon names. Null when both are empty.</summary>
    public static string? MergedPrompt(string userPrompt, string? language, IReadOnlyList<string>? userTerms = null, ProtectedLexiconMatcher? lexicon = null)
    {
        ArgumentNullException.ThrowIfNull(userPrompt);
        var trimmed = userPrompt.Trim();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var hints = (userTerms ?? Array.Empty<string>()).Reverse()
            .Concat((lexicon ?? ProtectedLexiconService.Shared).VocabularyHints(language, HintLimit))
            .Where(h => h.Length > 0 && seen.Add(h.ToLowerInvariant()))
            .Take(HintLimit)
            .ToList();
        if (hints.Count == 0)
        {
            return trimmed.Length == 0 ? null : trimmed;
        }

        var lexiconPrompt = $"Use exact spelling for these names when relevant: {string.Join(", ", hints)}.";
        return trimmed.Length == 0 ? lexiconPrompt : $"{trimmed}\n{lexiconPrompt}";
    }
}
