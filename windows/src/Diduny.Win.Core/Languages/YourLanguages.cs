using Diduny.Win.Core.Net;

namespace Diduny.Win.Core.Languages;

// Port of: YourLanguages (Diduny/Core/Models/YourLanguages.swift)
/// <summary>
/// "Your languages": the ordered languages every language menu shows first. Pure value. Codes outside the 60 Diduny
/// Cloud languages (Maltese) can be stored; only the 60 form pairs and targets.
/// </summary>
public sealed class YourLanguages : IEquatable<YourLanguages>
{
    public static readonly IReadOnlyList<string> DefaultCodes = ["en", "uk"];

    private YourLanguages(IReadOnlyList<string> codes) => Codes = codes;

    /// <summary>Normalized, deduplicated, never empty.</summary>
    public IReadOnlyList<string> Codes { get; }

    /// <summary>The codes Diduny Cloud translates (the 60), in list order.</summary>
    public IReadOnlyList<string> TranslatableCodes => [.. Codes.Where(c => SupportedLanguage.NormalizedCode(c) == c)];

    /// <summary>Every two translatable languages, in list order: six for four languages.</summary>
    public IReadOnlyList<TranslationLanguagePair> Pairs
    {
        get
        {
            var codes = TranslatableCodes;
            var pairs = new List<TranslationLanguagePair>();
            for (var first = 0; first < codes.Count; first++)
            {
                for (var second = first + 1; second < codes.Count; second++)
                {
                    pairs.Add(new TranslationLanguagePair(codes[first], codes[second]));
                }
            }

            return pairs;
        }
    }

    /// <summary>Null when no valid code is left: the list keeps at least one language.</summary>
    public static YourLanguages? Create(IEnumerable<string> rawCodes)
    {
        ArgumentNullException.ThrowIfNull(rawCodes);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var codes = rawCodes.Select(SupportedLanguage.NormalizedIsoCode).OfType<string>().Where(seen.Add).ToList();
        return codes.Count == 0 ? null : new YourLanguages(codes);
    }

    /// <summary>Languages of the stored pairs in pair order (A then B). With no stored pair, the favorites, then the
    /// languages of the pair the app uses today, so that pair stays offered.</summary>
    public static YourLanguages Derived(
        IReadOnlyList<TranslationLanguagePair>? storedPairs,
        IReadOnlyList<string> favorites,
        TranslationLanguagePair defaultPair)
    {
        ArgumentNullException.ThrowIfNull(favorites);
        ArgumentNullException.ThrowIfNull(defaultPair);
        var codes = storedPairs is not null ? storedPairs.SelectMany(p => p.Codes) : favorites.Concat(defaultPair.Codes);
        return Create(codes) ?? Create(DefaultCodes)!;
    }

    /// <summary>A newly picked language goes to the end.</summary>
    public YourLanguages Adding(string code) => Create([.. Codes, code]) ?? this;

    /// <summary>Removing the last language is refused.</summary>
    public YourLanguages Removing(string code)
    {
        var removed = SupportedLanguage.NormalizedIsoCode(code);
        return Create(Codes.Where(c => c != removed)) ?? this;
    }

    /// <summary>The pairs to offer: a stored pair with the same two languages replaces the derived one, so it keeps
    /// its direction and id.</summary>
    public IReadOnlyList<TranslationLanguagePair> OfferedPairs(IReadOnlyList<TranslationLanguagePair> stored)
    {
        ArgumentNullException.ThrowIfNull(stored);
        return [.. Pairs.Select(derived => stored.FirstOrDefault(s => s.HasSameLanguages(derived)) ?? derived)];
    }

    /// <summary>The one pair: the default pair if it is offered, else the first offered pair; null with fewer than two
    /// translatable languages. The default pair keeps its direction until a pair with its languages is stored.</summary>
    public TranslationLanguagePair? Pair(TranslationLanguagePair defaultPair, IReadOnlyList<TranslationLanguagePair> stored)
    {
        ArgumentNullException.ThrowIfNull(defaultPair);
        ArgumentNullException.ThrowIfNull(stored);
        var offered = OfferedPairs([.. stored, defaultPair]);
        return offered.FirstOrDefault(p => p.HasSameLanguages(defaultPair)) ?? (offered.Count > 0 ? offered[0] : null);
    }

    /// <summary>The one default target: the stored one while it is in the list, else the first translatable language.
    /// Language B of the default pair only when no language in the list is translatable.</summary>
    public string Target(string? stored, TranslationLanguagePair defaultPair)
    {
        ArgumentNullException.ThrowIfNull(defaultPair);
        var candidates = TranslatableCodes;
        if (SupportedLanguage.NormalizedCode(stored) is { } normalized && candidates.Contains(normalized))
        {
            return normalized;
        }

        return candidates.Count > 0 ? candidates[0] : defaultPair.LanguageB;
    }

    public bool Equals(YourLanguages? other) => other is not null && Codes.SequenceEqual(other.Codes);

    public override bool Equals(object? obj) => Equals(obj as YourLanguages);

    public override int GetHashCode() => string.Join(',', Codes).GetHashCode(StringComparison.Ordinal);
}
