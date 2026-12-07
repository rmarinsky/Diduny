using Diduny.Win.Core.Tests.Typing;
using Diduny.Win.Core.Typing;
using Diduny.Win.Core.Typing.Papuga;

namespace Diduny.Win.Core.Tests.Typing.Papuga;

// Port of: NarrowTypoCorrectorTests (Packages/PapugaKit/Tests/PapugaKitTests/NarrowTypoCorrectorTests.swift), 3 tests.
// Windows: the kVK_ANSI_* key codes become set-1 scan codes (q 0x10 ... p 0x19, a 0x1E ... l 0x26, n 0x31, m 0x32).
public sealed class NarrowTypoCorrectorTests
{
    private static readonly Dictionary<string, ushort> Keys = new()
    {
        ["q"] = 0x10,
        ["w"] = 0x11,
        ["e"] = 0x12,
        ["r"] = 0x13,
        ["t"] = 0x14,
        ["a"] = 0x1E,
        ["s"] = 0x1F,
        ["d"] = 0x20,
        ["o"] = 0x18,
        ["p"] = 0x19,
        ["h"] = 0x23,
        ["l"] = 0x26,
        ["m"] = 0x32,
        ["n"] = 0x31,
        ["i"] = 0x17,
    };

    private static string? Correct(string word, FakeSpellChecker checker) =>
        NarrowTypoCorrector.Correction(word, "en", checker, c => Keys.TryGetValue(c, out var key) ? key : null);

    [Fact]
    public void Fixes_transposition_and_neighbour_key_with_one_common_candidate()
    {
        var checker = new FakeSpellChecker()
            .Known("en", 9000, "there", "world")
            .Guess("en", "tehre", "there")
            .Guess("en", "worls", "world");
        Assert.Equal("there", Correct("tehre", checker));
        Assert.Equal("There", Correct("Tehre", checker));
        Assert.Equal("world", Correct("worls", checker));
    }

    [Fact]
    public void Leaves_everything_outside_the_class_alone()
    {
        var checker = new FakeSpellChecker()
            .Known("en", 9000, "there", "three", "hello", "world")
            .Known("en", 5, "rare")
            .Guess("en", "tehre", "there", "three")
            .Guess("en", "helo", "hello")
            .Guess("en", "hellp", "hello")
            .Guess("en", "worlm", "world")
            .Guess("en", "raer", "rare")
            .Guess("en", "theer", "there")
            .Guess("en", "thre", "there", "three");
        Assert.Null(Correct("thre", checker));
        Assert.Null(Correct("helo", checker));
        Assert.Null(Correct("worlm", checker));
        Assert.Null(Correct("raers", checker));
        Assert.Equal("hello", Correct("hellp", checker));
        Assert.Null(Correct("TEHRE", checker));
        checker.Learned.Add(FakeSpellChecker.Key("theer", "en"));
        Assert.Null(Correct("theer", checker));
    }

    [Fact]
    public void Neighbour_keys_are_same_row_only()
    {
        Assert.True(NarrowTypoCorrector.AreNeighbourKeys(0x1F, 0x20));
        Assert.False(NarrowTypoCorrector.AreNeighbourKeys(0x1F, 0x11));
        Assert.False(NarrowTypoCorrector.AreNeighbourKeys(0x1F, 0x21));
    }
}

// Port of: AutoFixCandidateSelectionTests (Packages/PapugaKit/Tests/PapugaKitTests/AutoFixCandidateSelectionTests.swift), 7 tests.
public sealed class AutoFixCandidateSelectionTests
{
    private static AutoFixTargetCandidate Candidate(string id, double score, string lang = "uk", string text = "x") =>
        new(id, lang, text, score);

    [Fact]
    public void Select_returns_null_for_empty_candidates() =>
        Assert.Null(AutoFixCandidateGenerator.Select([], 0.1, 0.3, 0.15));

    [Fact]
    public void Select_picks_highest_margin()
    {
        var selection = AutoFixCandidateGenerator.Select([Candidate("a", 0.4), Candidate("b", 0.9), Candidate("c", 0.5)], 0.1, 0.3, 0.15);
        Assert.Equal("b", selection?.Best.TargetId);
        Assert.Equal("c", selection?.RunnerUp?.TargetId);
        Assert.False(selection?.IsAmbiguous);
    }

    [Fact]
    public void Select_flags_ambiguous_when_top_two_are_close()
    {
        var selection = AutoFixCandidateGenerator.Select([Candidate("uk", 0.90), Candidate("ru", 0.85)], 0.1, 0.3, 0.15);
        Assert.Equal("uk", selection?.Best.TargetId);
        Assert.True(selection?.IsAmbiguous);
    }

    [Fact]
    public void Select_zero_separation_never_ambiguous()
    {
        var selection = AutoFixCandidateGenerator.Select([Candidate("uk", 0.90), Candidate("ru", 0.89)], 0.1, 0.3, 0.0);
        Assert.False(selection?.IsAmbiguous);
        Assert.Equal("uk", selection?.Best.TargetId);
    }

    [Fact]
    public void Select_not_ambiguous_when_runner_up_below_threshold()
    {
        var selection = AutoFixCandidateGenerator.Select([Candidate("a", 0.40), Candidate("b", 0.26)], 0.10, 0.30, 0.15);
        Assert.Equal("a", selection?.Best.TargetId);
        Assert.False(selection?.IsAmbiguous);
    }

    [Fact]
    public void Select_tie_break_is_stable_by_input_order()
    {
        var selection = AutoFixCandidateGenerator.Select([Candidate("first", 0.8), Candidate("second", 0.8)], 0.1, 0.3, 0.15);
        Assert.Equal("first", selection?.Best.TargetId);
    }

    /// <summary>
    /// Mac: real US / German / Ukrainian-PC layouts and the real scorer. Windows (until S1's layout dump and NGramScorer):
    /// FakeLayouts US and Ukrainian (Enhanced); German types g/h/b/d/s/n like US, so it is the US table and must be
    /// dropped; a fake scorer gives the scores. The Mac fact under test is the drop of the identical mapping.
    /// </summary>
    [Fact]
    public void Ghbdsn_resolves_to_ukrainian_not_german()
    {
        var current = FakeLayouts.EnUs;
        (string Id, string Lang, KeyboardLayoutMap Map)[] targets =
        [
            ("00000407", "de", FakeLayouts.EnUs),
            ("00020422", "uk", FakeLayouts.UkUa),
        ];
        var scorer = new FakeScorer { Default = 0.05 }.Set("uk", "привіт", 0.99).Set("de", "ghbdsn", 0.2);
        const string word = "ghbdsn";
        var scoreOriginal = scorer.Score(word, "en");

        var evaluated = new List<AutoFixTargetCandidate>();
        foreach (var (id, lang, map) in targets)
        {
            var mapped = CharacterMapper.Convert(word, current, map);
            if (mapped == word)
            {
                continue;
            }

            evaluated.Add(new AutoFixTargetCandidate(id, lang, mapped, scorer.Score(mapped, lang)));
        }

        var selection = AutoFixCandidateGenerator.Select(evaluated, scoreOriginal, 0.3, 0.15);
        Assert.Equal("00020422", selection?.Best.TargetId);
        Assert.Equal("привіт", selection?.Best.Candidate);
    }
}

// Port of: PhraseLayoutPolicyTests (Packages/PapugaKit/Tests/PapugaKitTests/PhraseLayoutPolicyTests.swift), 7 tests.
public sealed class PhraseLayoutPolicyTests
{
    private static PhraseTokenAssessment.LayoutCandidate Layout(string id) => new PhraseTokenAssessment.LayoutCandidate(id);

    [Fact]
    public void Punctuation_only_physical_keys_can_be_phrase_layout_evidence()
    {
        var assessment = PhraseLayoutPolicy.Assess("][", "їх", "en", "uk", "00020422", false,
            (word, language) => (word == "][" && language == "en") || (word == "їх" && language == "uk"));
        Assert.Equal(Layout("00020422"), assessment);
    }

    [Fact]
    public void Accepts_only_unanimous_layout_direction() =>
        Assert.Equal("uk", PhraseLayoutPolicy.UnanimousTarget([(PhraseTokenAssessment)Layout("uk"), Layout("uk"), Layout("uk")]));

    [Fact]
    public void Valid_or_spelling_token_vetoes_whole_phrase_conversion() =>
        Assert.Null(PhraseLayoutPolicy.UnanimousTarget([PhraseTokenAssessment.Keep, new PhraseTokenAssessment.SpellingCandidate("merge"), PhraseTokenAssessment.Keep]));

    [Fact]
    public void Ambiguous_or_mixed_direction_vetoes_whole_phrase_conversion()
    {
        Assert.Null(PhraseLayoutPolicy.UnanimousTarget([(PhraseTokenAssessment)Layout("uk"), PhraseTokenAssessment.Ambiguous, Layout("uk")]));
        Assert.Null(PhraseLayoutPolicy.UnanimousTarget([(PhraseTokenAssessment)Layout("uk"), Layout("en"), Layout("uk")]));
    }

    [Fact]
    public void Assessment_marks_valid_short_word_as_keep() =>
        Assert.Equal(PhraseTokenAssessment.Keep, PhraseLayoutPolicy.Assess("to", "ещ", "en", "uk", "uk", false, (word, language) => word == "to" && language == "en"));

    [Fact]
    public void Assessment_accepts_short_wrong_layout_token_only_when_target_is_valid() =>
        Assert.Equal(Layout("uk"), PhraseLayoutPolicy.Assess("ed", "був", "en", "uk", "uk", false, (word, language) => word == "був" && language == "uk"));

    [Fact]
    public void Assessment_classifies_same_script_correction_as_spelling_candidate() =>
        Assert.Equal(new PhraseTokenAssessment.SpellingCandidate("merge"), PhraseLayoutPolicy.Assess("marge", "merge", "en", "en", "en", false, (word, _) => word == "merge"));
}
