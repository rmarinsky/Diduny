namespace Diduny.Win.Core.Typing.Papuga.Spelling;

// Port of: LearnedVocabulary (Packages/PapugaKit/Sources/PapugaKit/Core/LearnedVocabulary.swift)
/// <summary>
/// Words to treat as already handled or known-good: the user's allowlist ("never fix") and both sides of their custom
/// rules (a rule source is already handled; a rule target is a correct word).
/// </summary>
public static class LearnedVocabulary
{
    public static IReadOnlySet<string> KnownGoodWords(IEnumerable<string> allowlist, IEnumerable<CustomAutoReplaceRule> rules)
    {
        ArgumentNullException.ThrowIfNull(allowlist);
        ArgumentNullException.ThrowIfNull(rules);
        var set = allowlist.Concat(rules.Select(rule => rule.Target))
            .Select(word => TokenNormalization.NormalizedCore(word).ToLowerInvariant())
            .ToHashSet(StringComparer.Ordinal);
        set.Remove(string.Empty);
        return set;
    }

    public static IReadOnlySet<string> HandledSources(IEnumerable<string> allowlist, IReadOnlyCollection<CustomAutoReplaceRule> rules)
    {
        ArgumentNullException.ThrowIfNull(rules);
        var set = new HashSet<string>(KnownGoodWords(allowlist, rules), StringComparer.Ordinal);
        foreach (var rule in rules)
        {
            set.Add(TokenNormalization.NormalizedCore(rule.Source).ToLowerInvariant());
        }

        set.Remove(string.Empty);
        return set;
    }
}
