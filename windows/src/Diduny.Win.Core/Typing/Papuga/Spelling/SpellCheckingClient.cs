namespace Diduny.Win.Core.Typing.Papuga.Spelling;

// Port of: MappedSpellingStatus (Packages/PapugaKit/Sources/PapugaKit/Core/SpellCheckingClient.swift)
public enum MappedSpellingStatus
{
    /// <summary>No authority can answer for this language.</summary>
    Unavailable,
    Correct,
    Misspelled,
}

// Port of: ScoredGuess (Packages/PapugaKit/Sources/PapugaKit/Core/SpellCheckingClient.swift)
public readonly record struct ScoredGuess(string Term, int Distance, int Count)
{
    public double LogFrequency => Count > 0 ? Math.Log10(1 + (double)Count) : 0;
}

// Port of: SpellCheckingClient and its protocol extension (Packages/PapugaKit/Sources/PapugaKit/Core/SpellCheckingClient.swift)
/// <summary>A spell checker. The default members are the Swift protocol extension; call them through the interface.</summary>
public interface ISpellCheckingClient
{
    bool IsExplicitlyKnown(string word, string language) => false;

    double LogFrequency(string word, string language) => 0;

    bool IsMisspelled(string word, string language);

    IReadOnlyList<string> Guesses(string word, string language);

    IReadOnlyList<ScoredGuess> RankedGuesses(string word, string language) =>
        [.. Guesses(word, language).Select(term => new ScoredGuess(
            term,
            SymSpell.DamerauLevenshtein(word.ToLowerInvariant(), term.ToLowerInvariant()),
            0))];

    MappedSpellingStatus MappedSpellingStatus(string word, string language) =>
        IsMisspelled(word, language) ? Spelling.MappedSpellingStatus.Misspelled : Spelling.MappedSpellingStatus.Correct;
}

/// <summary>
/// The spelling authority behind <see cref="HybridSpellChecker"/> (Mac: <c>SystemSpellCheckingClient</c> over
/// NSSpellChecker, spec 13 section 4.4). <see cref="Supports"/> is the Windows form of the Mac
/// <c>HybridSpellChecker.systemSupports</c> (NSSpellChecker.availableLanguages, compared on the base code).
/// </summary>
public interface ISpellingAuthority : ISpellCheckingClient
{
    bool Supports(string language);

    /// <summary>The base language code: "en_GB" and "en-GB" → "en".</summary>
    static string BaseLanguage(string language)
    {
        ArgumentNullException.ThrowIfNull(language);
        var end = language.IndexOfAny(['_', '-']);
        return (end < 0 ? language : language[..end]).ToLowerInvariant();
    }
}
