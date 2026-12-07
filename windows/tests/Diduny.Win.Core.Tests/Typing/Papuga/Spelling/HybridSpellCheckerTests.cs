using System.Diagnostics;
using Diduny.Win.Core.Typing.Papuga;
using Diduny.Win.Core.Typing.Papuga.Spelling;

namespace Diduny.Win.Core.Tests.Typing.Papuga.Spelling;

// Port of: the HybridSpellChecker tests of HybridDictionaryTests
// (Packages/PapugaKit/Tests/PapugaKitTests/Benchmarks/HybridDictionaryTests.swift). The DictionaryBuilder and bundled-data
// tests of the same Swift file are in DictionaryBuilderTests.
public sealed class HybridSpellCheckerTests(ITestOutputHelper output)
{
    /// <summary>System double that flags everything as misspelled and returns a fixed guess.</summary>
    private sealed class AllWrongSpellChecker : ISpellCheckingClient
    {
        public bool IsMisspelled(string word, string language) => true;

        public IReadOnlyList<string> Guesses(string word, string language) => ["systemguess"];
    }

    private sealed class AllCorrectSpellChecker : ISpellCheckingClient
    {
        public bool IsMisspelled(string word, string language) => false;

        public IReadOnlyList<string> Guesses(string word, string language) => [];
    }

    private sealed class SelectiveSpellChecker(IReadOnlySet<string> accepted) : ISpellCheckingClient
    {
        public bool IsMisspelled(string word, string language) => !accepted.Contains(word.ToLowerInvariant());

        public IReadOnlyList<string> Guesses(string word, string language) => [];
    }

    private static Dictionary<string, SymSpell> Indexes(params (string Word, int Count)[] uk) =>
        DictionaryBuilder.Build(
            new Dictionary<string, IReadOnlyList<(string, int)>> { ["uk"] = uk },
            new Dictionary<string, IReadOnlyList<(string, int)>>());

    private static Dictionary<string, IReadOnlySet<string>> Learned(params string[] uk) =>
        new() { ["uk"] = uk.ToHashSet() };

    [Fact]
    public void Learned_known_only_removes_false_positives()
    {
        var hybrid = new HybridSpellChecker(new AllWrongSpellChecker(), learnedKnown: Learned("дев"));

        // The user's own word is now "known" → not flagged.
        Assert.False(hybrid.IsMisspelled("дев", "uk"));
        Assert.False(hybrid.IsMisspelled("ДЕВ", "uk")); // case-insensitive

        // Anything else still defers to the (authoritative) system checker.
        Assert.True(hybrid.IsMisspelled("кнокп", "uk"));
    }

    [Fact]
    public void Normalizes_ukrainian_apostrophe_variants_for_explicit_vocabulary()
    {
        var hybrid = new HybridSpellChecker(new AllWrongSpellChecker(), Indexes(("п'ять", 16)));

        Assert.True(hybrid.IsExplicitlyKnown("п'ять", "uk"));
        Assert.True(hybrid.IsExplicitlyKnown("пʼять", "uk"));
        Assert.True(hybrid.IsExplicitlyKnown("п’ять", "uk"));
    }

    [Fact]
    public void Guesses_put_symspell_corrections_first()
    {
        var hybrid = new HybridSpellChecker(new AllWrongSpellChecker(), Indexes(("привіт", 100)));
        var guesses = hybrid.Guesses("привт", "uk");

        Assert.Equal("привіт", guesses[0]);        // SymSpell correction first
        Assert.Contains("systemguess", guesses);   // system guess still merged in
    }

    /// <summary>An authority that accepts every token is not spelling evidence: fall back to explicit words.</summary>
    [Fact]
    public void Unreliable_system_falls_back_to_explicit_vocabulary()
    {
        var hybrid = new HybridSpellChecker(new AllCorrectSpellChecker(), Indexes(("привіт", 100)));

        Assert.False(hybrid.IsMisspelled("привіт", "uk"));
        Assert.Equal(MappedSpellingStatus.Correct, hybrid.MappedSpellingStatus("привіт", "uk"));
        Assert.True(hybrid.IsMisspelled("привчт", "uk"));
        Assert.Equal(MappedSpellingStatus.Unavailable, hybrid.MappedSpellingStatus("привчт", "uk"));
    }

    [Fact]
    public void Reliable_system_still_accepts_uncommon_words_outside_index()
    {
        var hybrid = new HybridSpellChecker(
            new SelectiveSpellChecker(new HashSet<string> { "рідковживане" }),
            Indexes(("привіт", 100)));

        Assert.False(hybrid.IsMisspelled("рідковживане", "uk"));
        Assert.Equal(MappedSpellingStatus.Correct, hybrid.MappedSpellingStatus("рідковживане", "uk"));
    }

    /// <summary>S1 verify: the index only promotes.</summary>
    [Fact]
    public void System_rejection_still_fails_closed()
    {
        var hybrid = new HybridSpellChecker(new AllWrongSpellChecker(), Indexes(("привіт", 100)));

        // Index promotes it even though the system rejects everything.
        Assert.Equal(MappedSpellingStatus.Correct, hybrid.MappedSpellingStatus("привіт", "uk"));

        // Nothing vouches for this one and the system rejects it → suppress.
        Assert.Equal(MappedSpellingStatus.Misspelled, hybrid.MappedSpellingStatus("кнокп", "uk"));
    }

    /// <summary>A learned word is correct even when neither the index nor the system knows it.</summary>
    [Fact]
    public void Learned_overlay_promotes_without_an_index()
    {
        var hybrid = new HybridSpellChecker(new AllWrongSpellChecker(), learnedKnown: Learned("пофіксити"));

        Assert.Equal(MappedSpellingStatus.Correct, hybrid.MappedSpellingStatus("пофіксити", "uk"));
        Assert.Equal(MappedSpellingStatus.Correct, hybrid.MappedSpellingStatus("ПОФІКСИТИ", "uk"));
    }

    /// <summary>Without an index the authority decides. Windows bundles no French dictionary (Q72: ISpellChecker for
    /// third languages is not in S1), so this skips as it does on a Mac without one.</summary>
    [Fact]
    public void Without_index_falls_back_to_system()
    {
        if (!HybridSpellChecker.SystemSupports("fr"))
        {
            Assert.Skip("no French dictionary on this machine");
        }

        var hybrid = new HybridSpellChecker(new AllWrongSpellChecker());
        Assert.True(hybrid.IsMisspelled("anything", "fr"));
        Assert.Equal(["systemguess"], hybrid.Guesses("anything", "fr"));
        Assert.Equal(MappedSpellingStatus.Misspelled, hybrid.MappedSpellingStatus("anything", "fr"));
    }

    /// <summary>Unavailable means "no authority can answer", not "no SymSpell index".</summary>
    [Fact]
    public void Unsupported_language_is_unavailable_rather_than_misspelled()
    {
        var hybrid = new HybridSpellChecker(new AllWrongSpellChecker());

        Assert.False(HybridSpellChecker.SystemSupports("zz"));
        Assert.Equal(MappedSpellingStatus.Unavailable, hybrid.MappedSpellingStatus("anything", "zz"));
    }

    [Fact]
    public void SystemSupports_matches_on_the_base_language_code()
    {
        Assert.True(HybridSpellChecker.SystemSupports("en"));
        Assert.True(HybridSpellChecker.SystemSupports("en_US"));
        Assert.False(HybridSpellChecker.SystemSupports(string.Empty));
    }

    // Windows: the production checker over the bundled Hunspell authority (spec 13 section 4.4).

    [Fact]
    public async Task Production_checker_over_hunspell()
    {
        // Q81 numbers for the PR: load time and the managed heap growth (indexes + both Hunspell dictionaries).
        var heapBefore = GC.GetTotalMemory(forceFullCollection: true);
        var watch = Stopwatch.StartNew();
        var hybrid = HybridSpellChecker.Production(
            allowlist: ["пофіксити"],
            rules: [new CustomAutoReplaceRule { Source = "nfrj;", Target = "також" }]);
        await hybrid.IndexLoad;
        output.WriteLine($"index load {watch.ElapsedMilliseconds} ms");
        output.WriteLine($"indexes: managed heap +{(GC.GetTotalMemory(forceFullCollection: true) - heapBefore) / (1024 * 1024)} MB");
        HunspellSpellChecker.Shared.Prepare();
        output.WriteLine($"with Hunspell {watch.ElapsedMilliseconds} ms");
        GC.KeepAlive(hybrid);
        output.WriteLine($"managed heap +{(GC.GetTotalMemory(forceFullCollection: true) - heapBefore) / (1024 * 1024)} MB");

        Assert.Equal(new HashSet<string> { "uk", "en" }, hybrid.IndexedLanguages);
        Assert.Equal(MappedSpellingStatus.Correct, hybrid.MappedSpellingStatus("привіт", "uk"));
        Assert.Equal(MappedSpellingStatus.Correct, hybrid.MappedSpellingStatus("сімʼя", "uk"));
        Assert.Equal(MappedSpellingStatus.Correct, hybrid.MappedSpellingStatus("пофіксити", "uk"));
        Assert.Equal(MappedSpellingStatus.Correct, hybrid.MappedSpellingStatus("hello", "en"));
        Assert.Equal(MappedSpellingStatus.Misspelled, hybrid.MappedSpellingStatus("руддщ", "uk"));
        Assert.Equal(MappedSpellingStatus.Misspelled, hybrid.MappedSpellingStatus("ghbdsn", "en"));
        Assert.Equal(MappedSpellingStatus.Unavailable, hybrid.MappedSpellingStatus("привет", "ru"));
        Assert.True(hybrid.IsExplicitlyKnown("п'ять", "uk"));
        Assert.True(hybrid.LogFrequency("привіт", "uk") > 0);
        Assert.Contains("hello", hybrid.Guesses("helo", "en").Take(6));
        Assert.Equal(1, hybrid.RankedGuesses("helo", "en")[0].Distance);
    }

    [Fact]
    public void Learned_vocabulary_known_good_words_and_handled_sources()
    {
        CustomAutoReplaceRule[] rules = [new() { Source = "nfrj;", Target = "Також," }];

        Assert.Equal(new HashSet<string> { "дев", "також" }, LearnedVocabulary.KnownGoodWords(["«Дев»", " "], rules));
        Assert.Equal(new HashSet<string> { "дев", "також", "nfrj" }, LearnedVocabulary.HandledSources(["дев"], rules));
    }
}
