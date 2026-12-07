namespace Diduny.Win.Core.Typing.Papuga;

// Port of: CustomAutoReplaceRule (Packages/PapugaKit/Sources/PapugaKit/Core/CustomAutoReplaceRule.swift), the
// matching methods. The data is declared in Ports.cs.
public sealed partial record CustomAutoReplaceRule
{
    public bool Matches(string word)
    {
        var candidate = MatchesFullToken == true ? word : new BufferedToken(word).Core;
        return Graphemes.EqualsIgnoringCase(Source, candidate);
    }

    public bool Matches(BufferedToken token) =>
        Graphemes.EqualsIgnoringCase(Source, MatchesFullToken == true ? token.RawText : token.Core);

    public bool HasSameMatchScope(CustomAutoReplaceRule other) =>
        HasSameMatchScope(other.Source, other.MatchesFullToken == true);

    public bool HasSameMatchScope(string otherSource, bool otherMatchesFullToken)
    {
        if ((MatchesFullToken == true) != otherMatchesFullToken)
        {
            return false;
        }

        var lhs = MatchesFullToken == true ? Source : BufferedToken.NormalizedCore(Source);
        var rhs = otherMatchesFullToken ? otherSource : BufferedToken.NormalizedCore(otherSource);
        return Graphemes.EqualsIgnoringCase(lhs, rhs);
    }
}

// Port of: LearnedVocabulary (Packages/PapugaKit/Sources/PapugaKit/Core/LearnedVocabulary.swift)
/// <summary>Words treated as already handled: the allowlist and both sides of the custom rules.</summary>
public static class LearnedVocabulary
{
    public static HashSet<string> KnownGoodWords(IEnumerable<string> allowlist, IEnumerable<CustomAutoReplaceRule> rules)
    {
        var set = new HashSet<string>(
            allowlist.Concat(rules.Select(r => r.Target)).Select(w => BufferedToken.NormalizedCore(w).ToLowerInvariant()),
            StringComparer.Ordinal);
        set.Remove(string.Empty);
        return set;
    }

    public static HashSet<string> HandledSources(IReadOnlyList<string> allowlist, IReadOnlyList<CustomAutoReplaceRule> rules)
    {
        var set = KnownGoodWords(allowlist, rules);
        foreach (var rule in rules)
        {
            set.Add(BufferedToken.NormalizedCore(rule.Source).ToLowerInvariant());
        }

        set.Remove(string.Empty);
        return set;
    }
}
