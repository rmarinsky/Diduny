namespace Diduny.Win.Core.Typing.Papuga;

// Port of: MappedSpellingStatus (Packages/PapugaKit/Sources/PapugaKit/Core/SpellCheckingClient.swift)
public enum MappedSpellingStatus
{
    /// <summary>No trustworthy dictionary for the language (fail closed).</summary>
    Unavailable,
    Correct,
    Misspelled,
}

// Port of: ScoredGuess (Packages/PapugaKit/Sources/PapugaKit/Core/SpellCheckingClient.swift)
public readonly record struct ScoredGuess(string Term, int Distance, int Count)
{
    public double LogFrequency => Count > 0 ? Math.Log10(1 + (double)Count) : 0;
}

// Port of: SpellCheckingClient (Packages/PapugaKit/Sources/PapugaKit/Core/SpellCheckingClient.swift), with the
// protocol extension's defaults as default interface members. Implemented by S1's HybridSpellChecker (spec 13 4.4).
public interface ISpellCheckingClient
{
    bool IsExplicitlyKnown(string word, string language) => false;

    double LogFrequency(string word, string language) => 0;

    bool IsMisspelled(string word, string language);

    IReadOnlyList<string> Guesses(string word, string language);

    IReadOnlyList<ScoredGuess> RankedGuesses(string word, string language) =>
        [.. Guesses(word, language).Select(term => new ScoredGuess(
            term,
            AutoFixDecision.SpellingEditDistance(word.ToLowerInvariant(), term.ToLowerInvariant()),
            0))];

    MappedSpellingStatus MappedSpellingStatus(string word, string language) =>
        IsMisspelled(word, language) ? Papuga.MappedSpellingStatus.Misspelled : Papuga.MappedSpellingStatus.Correct;
}

// Port of: LanguageScorer (Packages/PapugaKit/Sources/PapugaKit/Core/LanguageScorer.swift). Implemented by S1's
// NGramScorer. The algorithm picker is not ported (spec 13 section 0.2): Windows has one scorer.
public interface ILanguageScorer
{
    double Score(string text, string languageCode);
}
