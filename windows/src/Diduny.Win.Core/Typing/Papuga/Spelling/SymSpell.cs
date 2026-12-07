using System.Globalization;

namespace Diduny.Win.Core.Typing.Papuga.Spelling;

// Port of: SymSpell (Packages/PapugaKit/Sources/PapugaKit/Core/SymSpell.swift)
/// <summary>
/// Symmetric Delete spelling correction (Wolf Garbe, 2012). Precomputes, for every dictionary word, the strings
/// reachable by at most k deletions (on a <c>prefixLength</c> prefix) and maps them back to the word. A lookup deletes
/// the input the same way and probes the index. Works on grapheme clusters (Swift <c>Character</c>), not UTF-16 units.
/// Not thread-safe while building; lookups after the build are read-only.
/// </summary>
public sealed class SymSpell
{
    private readonly int maxDictionaryEditDistance;
    private readonly int prefixLength;
    private readonly Dictionary<string, int> words = new(StringComparer.Ordinal);
    // Delete key → the word (string) or words (List<string>, in insertion order, as the Swift array).
    private readonly Dictionary<string, object> deletes = new(StringComparer.Ordinal);
    private int maxDictionaryWordLength;

    public SymSpell(int maxDictionaryEditDistance = 2, int prefixLength = 7)
    {
        if (!(prefixLength > maxDictionaryEditDistance && prefixLength > 0))
        {
            throw new ArgumentOutOfRangeException(nameof(prefixLength));
        }

        this.maxDictionaryEditDistance = maxDictionaryEditDistance;
        this.prefixLength = prefixLength;
    }

    /// <summary>Word → count.</summary>
    public IReadOnlyDictionary<string, int> Words => words;

    public int WordCount => words.Count;

    public int DeleteEntryCount => deletes.Count;

    // MARK: - Build

    public void CreateDictionaryEntry(string key, int count)
    {
        ArgumentNullException.ThrowIfNull(key);
        if (count <= 0 || key.Length == 0)
        {
            return;
        }

        if (words.TryGetValue(key, out var existing))
        {
            words[key] = unchecked(existing + count);
            return; // deletes already generated for this key
        }

        words[key] = count;
        var characters = Graphemes.Split(key);
        maxDictionaryWordLength = Math.Max(maxDictionaryWordLength, characters.Length);

        foreach (var delete in EditsPrefix(key, characters))
        {
            // Most delete keys map to one word: keep that word itself, a list only from the second (Q81 memory).
            switch (deletes.TryGetValue(delete, out var value) ? value : null)
            {
                case null:
                    deletes[delete] = key;
                    break;
                case string single:
                    deletes[delete] = new List<string>(2) { single, key };
                    break;
                case List<string> list:
                    list.Add(key);
                    break;
            }
        }
    }

    /// <summary>Bulk-load a frequency dictionary (word, count).</summary>
    public void Load(IEnumerable<(string Word, int Count)> entries)
    {
        ArgumentNullException.ThrowIfNull(entries);
        foreach (var (word, count) in entries)
        {
            CreateDictionaryEntry(word.ToLowerInvariant(), count);
        }
    }

    private HashSet<string> EditsPrefix(string key, string[] characters)
    {
        var set = new HashSet<string>(StringComparer.Ordinal);
        if (characters.Length <= maxDictionaryEditDistance)
        {
            set.Add(string.Empty);
        }

        var prefix = characters.Length > prefixLength ? characters[..prefixLength] : characters;
        set.Add(characters.Length > prefixLength ? string.Concat(prefix) : key);
        Edits(prefix, 0, set);
        return set;
    }

    private void Edits(string[] characters, int editDistance, HashSet<string> set)
    {
        var nextDistance = editDistance + 1;
        if (characters.Length <= 1)
        {
            return;
        }

        for (var i = 0; i < characters.Length; i++)
        {
            var deleted = Remove(characters, i);
            if (set.Add(string.Concat(deleted)) && nextDistance < maxDictionaryEditDistance)
            {
                Edits(deleted, nextDistance, set);
            }
        }
    }

    // MARK: - Lookup

    /// <summary>Top-<paramref name="max"/> corrections of <paramref name="input"/> within
    /// <paramref name="maxEditDistance"/>, ranked by edit distance then frequency.</summary>
    public IReadOnlyList<SymSpellSuggestion> Lookup(string input, int? maxEditDistance = null, int max = 5)
    {
        ArgumentNullException.ThrowIfNull(input);
        var maxDistance = Math.Min(maxEditDistance ?? maxDictionaryEditDistance, maxDictionaryEditDistance);
        var phrase = input;
        var phraseChars = Graphemes.Split(phrase);
        var phraseLen = phraseChars.Length;
        if (phraseLen == 0)
        {
            return [];
        }

        if (phraseLen - maxDistance > maxDictionaryWordLength)
        {
            return [];
        }

        var suggestions = new List<SymSpellSuggestion>();
        var consideredDeletes = new HashSet<string>(StringComparer.Ordinal);
        var consideredSuggestions = new HashSet<string>(StringComparer.Ordinal) { phrase };

        // Exact match short-circuit.
        if (words.TryGetValue(phrase, out var exactCount))
        {
            suggestions.Add(new SymSpellSuggestion(phrase, 0, exactCount));
        }

        var phrasePrefixLen = Math.Min(phraseLen, prefixLength);
        var candidates = new List<string[]> { phraseChars[..phrasePrefixLen] };
        var ci = 0;

        while (ci < candidates.Count)
        {
            var candidateChars = candidates[ci];
            ci++;
            var candidate = string.Concat(candidateChars);
            var candidateLen = candidateChars.Length;
            var lengthDiff = phrasePrefixLen - candidateLen;
            if (lengthDiff > maxDistance)
            {
                continue;
            }

            if (deletes.TryGetValue(candidate, out var entry))
            {
                IReadOnlyList<string> dictWords = entry as List<string> ?? [(string)entry];
                foreach (var suggestion in dictWords)
                {
                    if (suggestion == phrase)
                    {
                        continue;
                    }

                    var suggestionChars = Graphemes.Split(suggestion);
                    var suggestionLen = suggestionChars.Length;
                    if (Math.Abs(suggestionLen - phraseLen) > maxDistance)
                    {
                        continue;
                    }

                    if (suggestionLen < candidateLen)
                    {
                        continue;
                    }

                    if (suggestionLen == candidateLen && suggestion != candidate)
                    {
                        continue;
                    }

                    if (!consideredSuggestions.Add(suggestion))
                    {
                        continue;
                    }

                    var distance = DamerauLevenshtein(phraseChars, suggestionChars, maxDistance);
                    if (distance >= 0 && distance <= maxDistance)
                    {
                        suggestions.Add(new SymSpellSuggestion(
                            suggestion,
                            distance,
                            words.TryGetValue(suggestion, out var count) ? count : 0));
                    }
                }
            }

            // Enqueue deletes of the candidate (within the prefix window).
            if (lengthDiff < maxDistance && candidateLen <= prefixLength)
            {
                for (var i = 0; i < candidateLen; i++)
                {
                    var deleted = Remove(candidateChars, i);
                    if (consideredDeletes.Add(string.Concat(deleted)))
                    {
                        candidates.Add(deleted);
                    }
                }
            }
        }

        // Swift sort is not stable; the order of equal (distance, count) pairs is unspecified there too.
        suggestions.Sort((lhs, rhs) =>
            lhs.Distance != rhs.Distance ? lhs.Distance.CompareTo(rhs.Distance) : rhs.Count.CompareTo(lhs.Count));
        return suggestions.Take(max).ToList();
    }

    // MARK: - Damerau-Levenshtein (optimal string alignment), bounded

    /// <summary>OSA distance over grapheme clusters; -1 when it exceeds <paramref name="max"/>.</summary>
    public static int DamerauLevenshtein(string a, string b, int max = int.MaxValue) =>
        DamerauLevenshtein(Graphemes.Split(a), Graphemes.Split(b), max);

    /// <summary>OSA distance; returns -1 early if it provably exceeds <paramref name="max"/>.</summary>
    public static int DamerauLevenshtein(string[] a, string[] b, int max = int.MaxValue)
    {
        ArgumentNullException.ThrowIfNull(a);
        ArgumentNullException.ThrowIfNull(b);
        var n = a.Length;
        var m = b.Length;
        if (n == 0)
        {
            return m;
        }

        if (m == 0)
        {
            return n;
        }

        if (Math.Abs(n - m) > max)
        {
            return -1;
        }

        var width = m + 1;
        var d = new int[(n + 1) * width];
        for (var i = 0; i <= n; i++)
        {
            d[i * width] = i;
        }

        for (var j = 0; j <= m; j++)
        {
            d[j] = j;
        }

        for (var i = 1; i <= n; i++)
        {
            var ai = a[i - 1];
            var rowMin = int.MaxValue;
            for (var j = 1; j <= m; j++)
            {
                var cost = string.Equals(ai, b[j - 1], StringComparison.Ordinal) ? 0 : 1;
                var value = Math.Min(
                    Math.Min(d[((i - 1) * width) + j] + 1, d[(i * width) + (j - 1)] + 1),
                    d[((i - 1) * width) + (j - 1)] + cost);
                if (i > 1 && j > 1
                    && string.Equals(ai, b[j - 2], StringComparison.Ordinal)
                    && string.Equals(a[i - 2], b[j - 1], StringComparison.Ordinal))
                {
                    value = Math.Min(value, d[((i - 2) * width) + (j - 2)] + 1);
                }

                d[(i * width) + j] = value;
                if (value < rowMin)
                {
                    rowMin = value;
                }
            }

            if (rowMin > max)
            {
                return -1;
            }
        }

        // The per-row prune bounds the cheapest cell in a row, not the final cell: re-check it.
        var distance = d[(n * width) + m];
        return distance > max ? -1 : distance;
    }

    private static string[] Remove(string[] characters, int index)
    {
        var deleted = new string[characters.Length - 1];
        Array.Copy(characters, 0, deleted, 0, index);
        Array.Copy(characters, index + 1, deleted, index, characters.Length - index - 1);
        return deleted;
    }
}

// Port of: SymSpell.Suggestion (Packages/PapugaKit/Sources/PapugaKit/Core/SymSpell.swift)
public readonly record struct SymSpellSuggestion(string Term, int Distance, int Count);

/// <summary>Swift <c>Array(string)</c>: the grapheme clusters of a string, with a fast path for plain BMP text.</summary>
internal static class Graphemes
{
    public static string[] Split(string text)
    {
        var simple = true;
        foreach (var character in text)
        {
            if (char.IsSurrogate(character) || character is '\r' or '‍' || IsCombining(character))
            {
                simple = false;
                break;
            }
        }

        if (simple)
        {
            var result = new string[text.Length];
            for (var i = 0; i < text.Length; i++)
            {
                result[i] = text[i].ToString();
            }

            return result;
        }

        return [.. TextElements.Of(text)];
    }

    private static bool IsCombining(char character)
    {
        if (character < 0x0300)
        {
            return false;
        }

        var category = CharUnicodeInfo.GetUnicodeCategory(character);
        return category is UnicodeCategory.NonSpacingMark or UnicodeCategory.SpacingCombiningMark
            or UnicodeCategory.EnclosingMark or UnicodeCategory.Format;
    }
}
