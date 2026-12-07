using System.Globalization;
using Diduny.Win.Core.Typing.Papuga;
using PapugaLexicon = Diduny.Win.Core.Typing.Papuga.ProtectedLexiconMatcher;

namespace Diduny.Win.Core.Vocabulary;

// Port of: TypingEngine.isVocabularyCandidate (Packages/PapugaKit/Sources/PapugaKit/Engine/TypingEngine.swift), with
// the helpers it calls: WordPlausibility.isWordLike (Packages/PapugaKit/Sources/PapugaKit/Core/WordPlausibility.swift)
// and ProtectedLexiconMatcher.normalizedToken / isEmailLike / isURLLike / isDomainLike
// (Packages/PapugaKit/Sources/PapugaKit/Core/ProtectedLexicon.swift).
// The helpers call S2's ports in Core/Typing/Papuga.
/// <summary>
/// True for a token that may become a Vocabulary word: looks like a word (letters, a vowel, at most 20 characters) and
/// not like an email, a URL, a domain, a tag or a variable. Characters are grapheme clusters, as Swift counts them.
/// </summary>
public static class VocabularyCandidate
{
    public static bool IsCandidate(string token)
    {
        var word = NormalizedToken(token);
        return GraphemeCount(word) <= 20 && !word.StartsWith('#') && !word.StartsWith('$')
            && IsWordLike(word)
            && !IsEmailLike(word) && !IsUrlLike(word)
            && !IsDomainLike(word);
    }

    // Port of: WordPlausibility.isWordLike (S2's port).
    internal static bool IsWordLike(string text) => WordPlausibility.IsWordLike(text);

    // Port of: ProtectedLexiconMatcher.normalizedToken, isURLLike, isEmailLike, isDomainLike (S2's port).
    internal static string NormalizedToken(string token) => PapugaLexicon.NormalizedToken(token);

    internal static bool IsUrlLike(string token) => PapugaLexicon.IsUrlLike(token);

    internal static bool IsEmailLike(string token) => PapugaLexicon.IsEmailLike(token);

    internal static bool IsDomainLike(string token) => PapugaLexicon.IsDomainLike(token);

    private static int GraphemeCount(string text) => text.Length == 0 ? 0 : new StringInfo(text).LengthInTextElements;
}
