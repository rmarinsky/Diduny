using System.Diagnostics;
using Diduny.Win.Core.Logging;

namespace Diduny.Win.Core.Typing.Papuga.Spelling;

// Port of: HybridSpellChecker (Packages/PapugaKit/Sources/PapugaKit/Engine/HybridSpellChecker.swift)
/// <summary>
/// The spelling authority (Windows: bundled Hunspell, spec 13 section 4.4) plus SymSpell candidate generation plus a
/// learned-known overlay. Order: learned overlay, then the frequency index, then the authority; the index can only
/// promote a word to correct, never demote one. The authority counts only for a language it supports and after it
/// passed the calibration probe (<c>жцщфґк</c> for uk/ru, <c>qxzvjk</c> otherwise); otherwise fail closed. Thread-safe.
/// </summary>
public sealed class HybridSpellChecker : ISpellCheckingClient
{
    private readonly ISpellCheckingClient system;
    private readonly Func<string, bool> systemSupports;
    private readonly Dictionary<string, HashSet<string>> learnedKnown;
    private readonly int maxEditDistance;
    private readonly Lock gate = new();
    private readonly Dictionary<string, bool> systemReliability = new(StringComparer.Ordinal);
    private IReadOnlyDictionary<string, SymSpell> indexes;

    /// <param name="system">The authority. Default: <see cref="HunspellSpellChecker.Shared"/>.</param>
    /// <param name="systemSupports">Which languages the authority answers for (Mac: <c>systemSupports</c>, from
    /// NSSpellChecker). Default: <paramref name="system"/>'s <see cref="ISpellingAuthority.Supports"/>, or
    /// <see cref="SystemSupports"/> for a client that is not an authority (test doubles).</param>
    public HybridSpellChecker(
        ISpellCheckingClient? system = null,
        IReadOnlyDictionary<string, SymSpell>? indexes = null,
        IReadOnlyDictionary<string, IReadOnlySet<string>>? learnedKnown = null,
        int maxEditDistance = 2,
        Func<string, bool>? systemSupports = null)
    {
        this.system = system ?? HunspellSpellChecker.Shared;
        this.systemSupports = systemSupports
            ?? (this.system is ISpellingAuthority authority ? authority.Supports : SystemSupports);
        this.indexes = indexes ?? new Dictionary<string, SymSpell>();
        this.learnedKnown = (learnedKnown ?? new Dictionary<string, IReadOnlySet<string>>()).ToDictionary(
            pair => pair.Key,
            pair => pair.Value.Select(VocabularyKey).ToHashSet(StringComparer.Ordinal),
            StringComparer.Ordinal);
        this.maxEditDistance = maxEditDistance;
    }

    /// <summary>The background index load started by <see cref="Production"/>; completed for other instances.</summary>
    public Task IndexLoad { get; private set; } = Task.CompletedTask;

    /// <summary>Which languages currently have a frequency index installed.</summary>
    public IReadOnlySet<string> IndexedLanguages
    {
        get
        {
            lock (gate)
            {
                return indexes.Keys.ToHashSet(StringComparer.Ordinal);
            }
        }
    }

    /// <summary>
    /// Builds a checker and starts the index load in the background (Mac: a utility queue). The host builds it once
    /// and keeps it. <paramref name="allowlist"/> and <paramref name="rules"/>: the typing settings.
    /// </summary>
    public static HybridSpellChecker Production(
        IEnumerable<string>? allowlist = null,
        IEnumerable<CustomAutoReplaceRule>? rules = null,
        ISpellCheckingClient? system = null)
    {
        var known = LearnedVocabulary.KnownGoodWords(allowlist ?? [], rules ?? []);
        var learnedKnown = known
            .GroupBy(word => word.Any(c => c is >= 'Ѐ' and <= 'ӿ') ? "uk" : "en")
            .ToDictionary(group => group.Key, group => (IReadOnlySet<string>)group.ToHashSet(StringComparer.Ordinal));
        var checker = new HybridSpellChecker(system, learnedKnown: learnedKnown);
        checker.IndexLoad = Task.Run(() =>
        {
            var watch = Stopwatch.StartNew();
            var before = GC.GetTotalMemory(forceFullCollection: false);
            var baseLists = new Dictionary<string, IReadOnlyList<(string, int)>>(StringComparer.Ordinal)
            {
                ["uk"] = DictionaryBuilder.LoadBundledBase("uk"),
                ["en"] = DictionaryBuilder.LoadBundledBase("en"),
            };
            var learned = DictionaryBuilder.LearnedFrequencies(
                learnedKnown.SelectMany(pair => pair.Value.Select(word => (word, pair.Key))));
            var built = DictionaryBuilder.Build(baseLists, learned);
            checker.InstallIndexes(built);

            // Q81: measure the indexes (counts and managed MB only, never words).
            var megabytes = (GC.GetTotalMemory(forceFullCollection: false) - before) / (1024.0 * 1024.0);
            Log.Input.Info(
                $"Papuga indexes: uk {built["uk"].WordCount} words, en {built["en"].WordCount} words, ~{Math.Round(megabytes)} MB managed, {watch.ElapsedMilliseconds} ms");
        });
        return checker;
    }

    /// <summary>Mac <c>vocabularyKey</c>: lowercase, with ʼ (U+02BC) and ’ (U+2019) folded to '.</summary>
    internal static string VocabularyKey(string word) =>
        word.ToLowerInvariant().Replace('ʼ', '\'').Replace('’', '\'');

    /// <summary>Mac <c>systemSupports</c>: whether the default authority answers for <paramref name="language"/>
    /// (Windows: the bundled Hunspell dictionaries, en and uk).</summary>
    public static bool SystemSupports(string language) =>
        !string.IsNullOrEmpty(ISpellingAuthority.BaseLanguage(language)) && HunspellSpellChecker.Shared.Supports(language);

    public void InstallIndexes(IReadOnlyDictionary<string, SymSpell> newIndexes)
    {
        ArgumentNullException.ThrowIfNull(newIndexes);
        lock (gate)
        {
            indexes = newIndexes;
        }
    }

    /// <summary><c>log10(1 + count)</c> for a word in the frequency list, 0 when absent. Ranking only.</summary>
    public double LogFrequency(string word, string language) =>
        Index(language) is { } index && index.Words.TryGetValue(VocabularyKey(word), out var count) && count > 0
            ? Math.Log10(1 + (double)count)
            : 0;

    /// <summary>Explicit vocabulary evidence (learned overlay or frequency index).</summary>
    public bool IsExplicitlyKnown(string word, string language)
    {
        var key = VocabularyKey(word);
        return LearnedContains(language, key) || Index(language)?.Words.ContainsKey(key) == true;
    }

    public bool IsMisspelled(string word, string language)
    {
        var key = VocabularyKey(word);
        if (LearnedContains(language, key) || Index(language)?.Words.ContainsKey(key) == true)
        {
            return false;
        }

        if (!systemSupports(language) || !SystemDictionaryIsReliable(language))
        {
            return true;
        }

        return system.IsMisspelled(word, language);
    }

    /// <summary>The frequency index may only promote a word to correct. <see cref="MappedSpellingStatus.Unavailable"/>:
    /// no authority can answer for this language.</summary>
    public MappedSpellingStatus MappedSpellingStatus(string word, string language)
    {
        var key = VocabularyKey(word);
        if (LearnedContains(language, key) || Index(language)?.Words.ContainsKey(key) == true)
        {
            return Spelling.MappedSpellingStatus.Correct;
        }

        if (!systemSupports(language) || !SystemDictionaryIsReliable(language))
        {
            return Spelling.MappedSpellingStatus.Unavailable;
        }

        return system.IsMisspelled(word, language) ? Spelling.MappedSpellingStatus.Misspelled : Spelling.MappedSpellingStatus.Correct;
    }

    public IReadOnlyList<string> Guesses(string word, string language) =>
        [.. RankedGuesses(word, language).Select(guess => guess.Term)];

    /// <summary>SymSpell guesses (max 6, distance ≤ 2, by distance then count), then the authority's guesses merged
    /// after them with their index count (0 when absent).</summary>
    public IReadOnlyList<ScoredGuess> RankedGuesses(string word, string language)
    {
        ArgumentNullException.ThrowIfNull(word);
        var probe = VocabularyKey(word);
        var merged = new List<ScoredGuess>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var index = Index(language);

        if (index is not null)
        {
            foreach (var suggestion in index.Lookup(probe, maxEditDistance, max: 6))
            {
                if (seen.Add(suggestion.Term))
                {
                    merged.Add(new ScoredGuess(suggestion.Term, suggestion.Distance, suggestion.Count));
                }
            }
        }

        foreach (var guess in system.Guesses(word, language))
        {
            var key = VocabularyKey(guess);
            if (!seen.Add(key))
            {
                continue;
            }

            merged.Add(new ScoredGuess(
                guess,
                SymSpell.DamerauLevenshtein(probe, key),
                index is not null && index.Words.TryGetValue(key, out var count) ? count : 0));
        }

        return merged;
    }

    private bool SystemDictionaryIsReliable(string language)
    {
        lock (gate)
        {
            if (systemReliability.TryGetValue(language, out var cached))
            {
                return cached;
            }
        }

        var baseLanguage = ISpellingAuthority.BaseLanguage(language);
        var calibrationToken = baseLanguage is "uk" or "ru" ? "жцщфґк" : "qxzvjk";
        var reliable = system.IsMisspelled(calibrationToken, language);
        lock (gate)
        {
            systemReliability[language] = reliable;
        }

        return reliable;
    }

    private bool LearnedContains(string language, string key) =>
        learnedKnown.TryGetValue(language, out var words) && words.Contains(key);

    private SymSpell? Index(string language)
    {
        lock (gate)
        {
            return indexes.TryGetValue(language, out var index) ? index : null;
        }
    }
}
