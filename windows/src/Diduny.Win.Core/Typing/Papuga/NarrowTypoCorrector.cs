using Diduny.Win.Core.Typing.Papuga.Spelling;

namespace Diduny.Win.Core.Typing.Papuga;

// Port of: NarrowTypoCorrector (Packages/PapugaKit/Sources/PapugaKit/Core/NarrowTypoCorrector.swift)
/// <summary>
/// The one class of spelling mistake safe enough to fix without asking: two neighbouring letters swapped, or a key
/// missed for the one beside it, in a word of five letters or more, where the dictionary offers exactly one common word
/// a single edit away. Windows: the ANSI rows are set-1 scan codes (spec 13 section 3.1).
/// </summary>
public static class NarrowTypoCorrector
{
    /// <summary>Q..] (0x10-0x1B), A..' (0x1E-0x28), Z../ (0x2C-0x35), left to right. Same-row neighbours only.</summary>
    private static readonly ushort[][] Rows =
    [
        [.. Enumerable.Range(0x10, 12).Select(c => (ushort)c)],
        [.. Enumerable.Range(0x1E, 11).Select(c => (ushort)c)],
        [.. Enumerable.Range(0x2C, 10).Select(c => (ushort)c)],
    ];

    public static bool AreNeighbourKeys(ushort lhs, ushort rhs) =>
        Rows.Any(row =>
        {
            var left = Array.IndexOf(row, lhs);
            var right = Array.IndexOf(row, rhs);
            return left >= 0 && right >= 0 && Math.Abs(left - right) == 1;
        });

    /// <summary>Whether <paramref name="typed"/> turns into <paramref name="intended"/> by one adjacent transposition or
    /// one neighbouring-key substitution. Elements are graphemes.</summary>
    public static bool IsFingerSlip(IReadOnlyList<string> typed, IReadOnlyList<string> intended, Func<string, ushort?> keyCode)
    {
        if (typed.Count != intended.Count)
        {
            return false;
        }

        var differing = Enumerable.Range(0, typed.Count).Where(i => typed[i] != intended[i]).ToList();
        if (differing.Count == 2 && differing[1] == differing[0] + 1)
        {
            return typed[differing[0]] == intended[differing[1]] && typed[differing[1]] == intended[differing[0]];
        }

        if (differing.Count == 1 && keyCode(typed[differing[0]]) is { } typedKey && keyCode(intended[differing[0]]) is { } intendedKey)
        {
            return AreNeighbourKeys(typedKey, intendedKey);
        }

        return false;
    }

    public static string? Correction(string word, string language, ISpellCheckingClient spellChecker, Func<string, ushort?> keyCode)
    {
        var lowered = word.ToLowerInvariant();
        var isCapitalized = word == Capitalize(lowered);
        if (Graphemes.Count(word) < 5
            || !Graphemes.Of(word).All(Graphemes.IsLetter)
            || !(word == lowered || isCapitalized)
            || spellChecker.IsExplicitlyKnown(lowered, language)
            || !spellChecker.IsMisspelled(lowered, language))
        {
            return null;
        }

        var typed = Graphemes.Of(lowered);
        var oneEditAway = spellChecker.RankedGuesses(lowered, language)
            .Select(g => g.Term.ToLowerInvariant())
            .Where(term => AutoFixDecision.SpellingEditDistance(lowered, term) == 1)
            .ToHashSet(StringComparer.Ordinal);

        // A second word one edit away means the dictionary cannot say which one was meant.
        if (oneEditAway.Count != 1)
        {
            return null;
        }

        var intended = oneEditAway.First();
        if (spellChecker.LogFrequency(intended, language) < 3 || !IsFingerSlip(typed, Graphemes.Of(intended), keyCode))
        {
            return null;
        }

        return word == lowered ? intended : Capitalize(intended);
    }

    private static string Capitalize(string text)
    {
        var elements = Graphemes.Of(text);
        return elements.Length == 0 ? text : elements[0].ToUpperInvariant() + string.Concat(elements.Skip(1));
    }
}
