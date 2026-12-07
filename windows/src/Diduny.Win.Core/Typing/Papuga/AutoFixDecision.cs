namespace Diduny.Win.Core.Typing.Papuga;

// Port of: AutoFixDecision (Packages/PapugaKit/Sources/PapugaKit/Core/AutoFixDecision.swift), the members that need no
// other PapugaKit type. ShouldSkipWord and IsInAllowlist (they need ProtectedLexiconMatcher and BufferedToken) and the
// engine members (AutoFixDecision+Engine.swift) are in other parts of this partial class.
public static partial class AutoFixDecision
{
    // Port of: AutoFixDecision.SkipReason
    public enum SkipReason
    {
        TooShort,
        ContainsDigits,
        ContainsForbiddenChars,
    }

    public static bool ShouldReplace(double scoreOriginal, double scoreCandidate, double threshold) =>
        scoreCandidate - scoreOriginal >= threshold;

    public static bool IsCrossScriptConversion(string original, string candidate)
    {
        var originalLatin = ContainsLatinLetter(original);
        var originalCyrillic = ContainsCyrillicLetter(original);
        var candidateLatin = ContainsLatinLetter(candidate);
        var candidateCyrillic = ContainsCyrillicLetter(candidate);

        return (originalLatin && candidateCyrillic && !candidateLatin)
            || (originalCyrillic && candidateLatin && !candidateCyrillic);
    }

    public static bool ContainsLatinLetter(string text)
    {
        foreach (var rune in text.EnumerateRunes())
        {
            if (rune.Value is (>= 65 and <= 90) or (>= 97 and <= 122))
            {
                return true;
            }
        }

        return false;
    }

    public static bool ContainsCyrillicLetter(string text)
    {
        foreach (var rune in text.EnumerateRunes())
        {
            if (rune.Value is >= 0x0400 and <= 0x04FF)
            {
                return true;
            }
        }

        return false;
    }

    public static double SpellingConfidence(string original, string suggestion, int editDistance)
    {
        var longestLength = Math.Max(Graphemes.Count(original), Graphemes.Count(suggestion));
        if (longestLength <= 0)
        {
            return 0;
        }

        var similarity = 1 - ((double)Math.Max(0, editDistance) / longestLength);
        return Math.Min(1, Math.Max(0, similarity));
    }

    /// <summary>Optimal string alignment distance over graphemes (Swift <c>Array(String)</c>).</summary>
    public static int SpellingEditDistance(string lhs, string rhs)
    {
        var a = Graphemes.Of(lhs);
        var b = Graphemes.Of(rhs);
        if (a.Length == 0)
        {
            return b.Length;
        }

        if (b.Length == 0)
        {
            return a.Length;
        }

        var distance = new int[a.Length + 1, b.Length + 1];
        for (var i = 0; i <= a.Length; i++)
        {
            distance[i, 0] = i;
        }

        for (var j = 0; j <= b.Length; j++)
        {
            distance[0, j] = j;
        }

        for (var i = 1; i <= a.Length; i++)
        {
            for (var j = 1; j <= b.Length; j++)
            {
                var cost = a[i - 1] == b[j - 1] ? 0 : 1;
                distance[i, j] = Math.Min(
                    Math.Min(distance[i - 1, j] + 1, distance[i, j - 1] + 1),
                    distance[i - 1, j - 1] + cost);

                if (i > 1 && j > 1 && a[i - 1] == b[j - 2] && a[i - 2] == b[j - 1])
                {
                    distance[i, j] = Math.Min(distance[i, j], distance[i - 2, j - 2] + 1);
                }
            }
        }

        return distance[a.Length, b.Length];
    }
}

public static partial class AutoFixDecision
{
    public static bool IsInAllowlist(string word, IEnumerable<string> allowlist)
    {
        var normalized = LowerCore(word);
        if (normalized.Length == 0)
        {
            return false;
        }

        return allowlist.Any(entry => LowerCore(entry) == normalized);
    }

    private static string LowerCore(string word) => BufferedToken.NormalizedCore(word).ToLowerInvariant();
}
