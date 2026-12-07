using Diduny.Win.Core.Typing.Papuga.Data;

namespace Diduny.Win.Core.Typing.Papuga.Spelling;

// Port of: DictionaryBuilder (Packages/PapugaKit/Sources/PapugaKit/Core/DictionaryBuilder.swift)
/// <summary>
/// Builds the per-language SymSpell indexes for the hybrid dictionary: a bundled base (the frequency lists, for day-1
/// coverage) plus a learned overlay (words the user types correctly).
/// </summary>
public static class DictionaryBuilder
{
    /// <summary>
    /// Reads the bundled <c>frequency_&lt;language&gt;.txt</c> ("word count" per line) plus the optional
    /// <c>frequency_&lt;language&gt;_supplement.txt</c> on top. Empty when neither is bundled.
    /// </summary>
    public static IReadOnlyList<(string Word, int Count)> LoadBundledBase(string language)
    {
        static IEnumerable<(string, int)> Read(string resource) =>
            PapugaResources.ReadText($"FrequencyWords.{resource}.txt") is { } text ? Parse(text) : [];

        return [.. Read($"frequency_{language}"), .. Read($"frequency_{language}_supplement")];
    }

    public static IReadOnlyList<(string Word, int Count)> Parse(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var result = new List<(string, int)>();
        foreach (var rawLine in text.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            // Swift splits on "\n" where "\r\n" files never occur; here a CRLF checkout must parse the same.
            var line = rawLine.EndsWith('\r') ? rawLine[..^1] : rawLine;

            // `#` starts a comment; the supplement is hand-edited and explains itself inline.
            var trimmed = TrimSpaces(line);
            if (trimmed.Length == 0 || trimmed.StartsWith('#'))
            {
                continue;
            }

            var space = trimmed.IndexOf(' ', StringComparison.Ordinal);
            var word = space < 0 ? trimmed : trimmed[..space];
            if (word.Length == 0)
            {
                continue;
            }

            var count = space < 0
                ? 1
                : int.TryParse(TrimSpaces(trimmed[(space + 1)..]), System.Globalization.NumberStyles.AllowLeadingSign, System.Globalization.CultureInfo.InvariantCulture, out var parsed)
                    ? parsed
                    : 1;
            result.Add((word, Math.Max(1, count)));
        }

        return result;
    }

    /// <summary>Word → frequency for the user's correctly typed words. <paramref name="words"/> are (token, language)
    /// pairs from replacement history, rule targets and the allowlist.</summary>
    public static IReadOnlyDictionary<string, IReadOnlyList<(string Word, int Count)>> LearnedFrequencies(
        IEnumerable<(string Token, string Language)> words)
    {
        ArgumentNullException.ThrowIfNull(words);
        var byLanguage = new Dictionary<string, Dictionary<string, int>>(StringComparer.Ordinal);
        foreach (var (raw, language) in words)
        {
            var token = TokenNormalization.NormalizedCore(raw).ToLowerInvariant();
            if (Graphemes.Split(token).Length < 2 || token.Any(char.IsWhiteSpace))
            {
                continue;
            }

            if (!byLanguage.TryGetValue(language, out var counts))
            {
                counts = new Dictionary<string, int>(StringComparer.Ordinal);
                byLanguage[language] = counts;
            }

            counts[token] = counts.GetValueOrDefault(token) + 1;
        }

        return byLanguage.ToDictionary(
            pair => pair.Key,
            pair => (IReadOnlyList<(string, int)>)[.. pair.Value.Select(entry => (entry.Key, entry.Value))],
            StringComparer.Ordinal);
    }

    /// <summary>
    /// One SymSpell per language from base + learned. Learned counts are weighted (20: a once-seen learned word sits
    /// near the base list's median of 16).
    /// </summary>
    public static Dictionary<string, SymSpell> Build(
        IReadOnlyDictionary<string, IReadOnlyList<(string Word, int Count)>> baseLists,
        IReadOnlyDictionary<string, IReadOnlyList<(string Word, int Count)>> learned,
        int learnedWeight = 20,
        int maxEditDistance = 2,
        int prefixLength = 7)
    {
        ArgumentNullException.ThrowIfNull(baseLists);
        ArgumentNullException.ThrowIfNull(learned);
        var result = new Dictionary<string, SymSpell>(StringComparer.Ordinal);
        foreach (var language in baseLists.Keys.Union(learned.Keys))
        {
            var symSpell = new SymSpell(maxEditDistance, prefixLength);
            foreach (var (word, count) in baseLists.GetValueOrDefault(language) ?? [])
            {
                symSpell.CreateDictionaryEntry(word.ToLowerInvariant(), count);
            }

            foreach (var (word, count) in learned.GetValueOrDefault(language) ?? [])
            {
                symSpell.CreateDictionaryEntry(word.ToLowerInvariant(), count * learnedWeight);
            }

            result[language] = symSpell;
        }

        return result;
    }

    /// <summary>Swift <c>trimmingCharacters(in: .whitespaces)</c>: spaces and tabs, not newlines.</summary>
    private static string TrimSpaces(string text) =>
        text.Trim(' ', '\t', ' ', ' ', ' ', ' ', ' ', ' ', ' ', ' ', ' ',
            ' ', ' ', ' ', ' ', ' ', ' ', '　');
}
