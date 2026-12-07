using System.Globalization;
using System.Text;

namespace Diduny.Win.Core.Vocabulary;

// Port of: TypingEngine.isVocabularyCandidate (Packages/PapugaKit/Sources/PapugaKit/Engine/TypingEngine.swift), with
// the helpers it calls: WordPlausibility.isWordLike (Packages/PapugaKit/Sources/PapugaKit/Core/WordPlausibility.swift)
// and ProtectedLexiconMatcher.normalizedToken / isEmailLike / isURLLike / isDomainLike
// (Packages/PapugaKit/Sources/PapugaKit/Core/ProtectedLexicon.swift).
// P8 merge note: S2 ports WordPlausibility and the PapugaKit ProtectedLexicon into Core/Typing/Papuga. After S2 merges,
// these private copies may call S2's ports; VocabularyCandidateTests keep both in step.
/// <summary>
/// True for a token that may become a Vocabulary word: looks like a word (letters, a vowel, at most 20 characters) and
/// not like an email, a URL, a domain, a tag or a variable. Characters are grapheme clusters, as Swift counts them.
/// </summary>
public static class VocabularyCandidate
{
    private const string Vowels = "aeiouyAEIOUYаеєиіїоуюяёэыАЕЄИІЇОУЮЯЁЭЫ";
    private const string TokenEdgePunctuation = " \t\n\r.,;:!?()[]{}<>\"'`“”‘’";
    private static readonly HashSet<string> InternalConnectors = ["'", "’", "ʼ", "-"];

    private static readonly HashSet<string> KnownTlds =
    [
        "ai", "app", "biz", "co", "com", "dev", "de", "edu", "fr", "io",
        "me", "net", "org", "ua", "uk", "us",
    ];

    public static bool IsCandidate(string token)
    {
        var word = NormalizedToken(token);
        return Graphemes(word).Count <= 20 && !word.StartsWith('#') && !word.StartsWith('$')
            && IsWordLike(word)
            && !IsEmailLike(word) && !IsUrlLike(word)
            && !IsDomainLike(word);
    }

    // Port of: WordPlausibility.isWordLike
    internal static bool IsWordLike(string text)
    {
        var characters = Graphemes(text.Trim());
        if (characters.Count < 2 || !IsLetter(characters[0]) || !IsLetter(characters[^1]))
        {
            return false;
        }

        // Letters, plus connectors strictly between letters. No digits, no stray punctuation or symbols.
        var previousWasConnector = false;
        foreach (var character in characters)
        {
            if (IsLetter(character))
            {
                previousWasConnector = false;
                continue;
            }

            if (!InternalConnectors.Contains(character) || previousWasConnector)
            {
                return false;
            }

            previousWasConnector = true;
        }

        // Must contain a vowel: kills consonant soup like "gktqhfqn".
        if (!characters.Any(IsVowel))
        {
            return false;
        }

        // No absurd consonant run. A connector neither counts as a consonant nor resets the run.
        var run = 0;
        foreach (var character in characters)
        {
            if (InternalConnectors.Contains(character))
            {
                continue;
            }

            if (IsVowel(character))
            {
                run = 0;
            }
            else if (++run >= 6)
            {
                return false;
            }
        }

        return true;
    }

    // Port of: ProtectedLexiconMatcher.normalizedToken
    internal static string NormalizedToken(string token) => token.Trim().Trim(TokenEdgePunctuation.ToCharArray());

    // Port of: ProtectedLexiconMatcher.isURLLike
    internal static bool IsUrlLike(string token)
    {
        var normalized = NormalizedToken(token).ToLowerInvariant();
        return normalized.Contains("://", StringComparison.Ordinal)
            || normalized.StartsWith("www.", StringComparison.Ordinal)
            || normalized.StartsWith("http:", StringComparison.Ordinal)
            || normalized.StartsWith("https:", StringComparison.Ordinal);
    }

    // Port of: ProtectedLexiconMatcher.isEmailLike
    internal static bool IsEmailLike(string token)
    {
        var normalized = NormalizedToken(token);
        if (!normalized.Contains('@', StringComparison.Ordinal) || normalized.StartsWith('@') || normalized.EndsWith('@'))
        {
            return false;
        }

        return normalized.Split('@', StringSplitOptions.RemoveEmptyEntries).Length == 2;
    }

    // Port of: ProtectedLexiconMatcher.isDomainLike, domainLabel
    internal static bool IsDomainLike(string token)
    {
        var normalized = NormalizedToken(token).ToLowerInvariant();
        if (!normalized.Contains('.', StringComparison.Ordinal)
            || normalized.Contains("..", StringComparison.Ordinal)
            || normalized.Contains('@', StringComparison.Ordinal)
            || normalized.Contains("://", StringComparison.Ordinal))
        {
            return false;
        }

        var parts = normalized.Split('.', StringSplitOptions.RemoveEmptyEntries);
        return parts.Length >= 2 && KnownTlds.Contains(parts[^1]) && parts[^2].Length > 0;
    }

    private static List<string> Graphemes(string text)
    {
        var result = new List<string>();
        var enumerator = StringInfo.GetTextElementEnumerator(text);
        while (enumerator.MoveNext())
        {
            result.Add(enumerator.GetTextElement());
        }

        return result;
    }

    /// <summary>Swift <c>Character.isLetter</c>: the first scalar of the cluster is a letter.</summary>
    private static bool IsLetter(string character) =>
        Rune.DecodeFromUtf16(character, out var rune, out _) == System.Buffers.OperationStatus.Done && Rune.IsLetter(rune);

    private static bool IsVowel(string character) => character.Length == 1 && Vowels.Contains(character[0], StringComparison.Ordinal);
}
