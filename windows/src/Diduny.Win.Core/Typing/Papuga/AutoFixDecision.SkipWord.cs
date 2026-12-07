namespace Diduny.Win.Core.Typing.Papuga;

// Port of: AutoFixDecision.shouldSkipWord (Packages/PapugaKit/Sources/PapugaKit/Core/AutoFixDecision.swift)
public static partial class AutoFixDecision
{
    public static SkipReason? ShouldSkipWord(string word, int minLength = 2)
    {
        if (Graphemes.Count(word) < minLength)
        {
            return SkipReason.TooShort;
        }

        // `.` and `/` are NOT blanket-forbidden: on Ukrainian `.` is `ю`, so `.hsq` maps to `юрій`. Only skip when the
        // token clearly looks URL/email-like.
        if (ProtectedLexiconMatcher.IsEmailLike(word)
            || ProtectedLexiconMatcher.IsUrlLike(word)
            || ProtectedLexiconMatcher.IsDomainLike(word)
            || word.StartsWith('#')
            || word.StartsWith('$'))
        {
            return SkipReason.ContainsForbiddenChars;
        }

        foreach (var character in Graphemes.Of(word))
        {
            if (Graphemes.IsNumber(character))
            {
                return SkipReason.ContainsDigits;
            }
        }

        return null;
    }
}
