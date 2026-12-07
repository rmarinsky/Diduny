using Diduny.Win.Core.Typing.Papuga.Spelling;
using Diduny.Win.Core.Typing.Papuga;
using SpellingStatus = Diduny.Win.Core.Typing.Papuga.Spelling.MappedSpellingStatus;

namespace Diduny.Win.Core.Tests.Typing.Papuga;

/// <summary>
/// A dictionary spell checker for tests (stands in for S1's HybridSpellChecker). Keys are "language:word" through
/// <see cref="Key"/>; a word is misspelled unless it has a count, is learned, or has an explicit status.
/// </summary>
internal sealed class FakeSpellChecker : ISpellCheckingClient
{
    /// <summary>Word counts per language (log frequency = log10(1 + count)).</summary>
    public Dictionary<string, int> Counts { get; } = new(StringComparer.Ordinal);

    /// <summary>Explicitly known words (learned / user-taught).</summary>
    public HashSet<string> Learned { get; } = new(StringComparer.Ordinal);

    public Dictionary<string, IReadOnlyList<string>> Suggestions { get; } = new(StringComparer.Ordinal);

    /// <summary>Overrides of <see cref="ISpellCheckingClient.MappedSpellingStatus"/>.</summary>
    public Dictionary<string, SpellingStatus> Statuses { get; } = new(StringComparer.Ordinal);

    /// <summary>Languages with no dictionary: status Unavailable, every word misspelled.</summary>
    public HashSet<string> UnavailableLanguages { get; } = new(StringComparer.Ordinal);

    public static string Key(string word, string language) => language + ":" + word;

    public FakeSpellChecker Known(string language, int count, params string[] words)
    {
        foreach (var word in words)
        {
            Counts[Key(word, language)] = count;
        }

        return this;
    }

    public FakeSpellChecker Guess(string language, string word, params string[] guesses)
    {
        Suggestions[Key(word, language)] = guesses;
        return this;
    }

    public bool IsExplicitlyKnown(string word, string language) => Learned.Contains(Key(word, language));

    public double LogFrequency(string word, string language) =>
        Counts.TryGetValue(Key(word, language), out var count) ? Math.Log10(1 + (double)count) : 0;

    public bool IsMisspelled(string word, string language) =>
        UnavailableLanguages.Contains(language)
        || (!Counts.ContainsKey(Key(word, language)) && !Learned.Contains(Key(word, language))
            && !(Statuses.TryGetValue(Key(word, language), out var status) && status == SpellingStatus.Correct));

    public IReadOnlyList<string> Guesses(string word, string language) =>
        Suggestions.TryGetValue(Key(word, language), out var guesses) ? guesses : [];

    public SpellingStatus MappedSpellingStatus(string word, string language)
    {
        if (Statuses.TryGetValue(Key(word, language), out var status))
        {
            return status;
        }

        if (UnavailableLanguages.Contains(language))
        {
            return SpellingStatus.Unavailable;
        }

        return IsMisspelled(word, language) ? SpellingStatus.Misspelled : SpellingStatus.Correct;
    }
}

/// <summary>A scorer for tests (stands in for S1's NGramScorer): fixed scores per "language:text", else a default.</summary>
internal sealed class FakeScorer : ILanguageScorer
{
    public Dictionary<string, double> Scores { get; } = new(StringComparer.Ordinal);

    public double Default { get; set; }

    public FakeScorer Set(string language, string text, double score)
    {
        Scores[FakeSpellChecker.Key(text, language)] = score;
        return this;
    }

    public double Score(string text, string languageCode) =>
        Scores.TryGetValue(FakeSpellChecker.Key(text, languageCode), out var score) ? score : Default;
}
