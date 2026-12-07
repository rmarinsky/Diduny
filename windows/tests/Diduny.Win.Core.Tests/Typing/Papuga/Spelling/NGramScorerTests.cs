using Diduny.Win.Core.Typing.Papuga;

namespace Diduny.Win.Core.Tests.Typing.Papuga.Spelling;

// Port of: LanguageScorerTests (Packages/PapugaKit/Tests/PapugaKitTests/LanguageScorerTests.swift), the tests that run
// on NGramScorer. Not ported: the AppleNLScorer tests (no Apple NL on Windows, Q73: languages without a model score 0),
// and the three AutoFixDecision.shouldReplace tests (they need S2's AutoFixDecision; they move to S2).
public sealed class NGramScorerTests
{
    private static readonly NGramScorer Scorer = new();

    [Theory]
    [InlineData("рфі", "has", "uk", "en")]
    [InlineData("lfdfq", "давай", "en", "uk")]
    [InlineData("dct", "все", "en", "uk")]
    [InlineData("рфі учзшкшутсу ещ", "has expirience to", "uk", "en")]
    public void Local_scorer_prefers_real_words_over_wrong_layout_text(string original, string candidate, string source, string target) =>
        Assert.True(
            Scorer.Score(candidate, target) > Scorer.Score(original, source) + 0.35,
            "Must favour the intended words");

    /// <summary>Swift test_all_algorithms_pick_uk_for_uk_word and test_AppleNL_scores_uk_word_higher_for_uk: Windows has
    /// one algorithm.</summary>
    [Theory]
    [InlineData("Україна та Київ")]
    [InlineData("Україна")]
    public void Picks_uk_for_uk_words(string text) =>
        Assert.True(Scorer.Score(text, "uk") > Scorer.Score(text, "en"));

    [Fact]
    public void Picks_en_for_real_en_word() =>
        Assert.True(Scorer.Score("hello", "en") >= Scorer.Score("hello", "uk"));

    [Fact]
    public void En_words_score_higher_for_en() =>
        Assert.True(Scorer.Score("hello world", "en") > Scorer.Score("hello world", "uk"));

    [Fact]
    public void Empty_text_returns_zero()
    {
        Assert.Equal(0, Scorer.Score(string.Empty, "en"));
        Assert.Equal(0, Scorer.Score("hello", string.Empty));
        Assert.Equal(0, Scorer.Score("   ", "en"));
    }

    /// <summary>OPEN-QUESTION Q73: a language without a model scores 0 (the Mac asks Apple NL).</summary>
    [Fact]
    public void Language_without_a_model_scores_zero() => Assert.Equal(0, Scorer.Score("привет мир", "ru"));

    [Fact]
    public void Unseen_word_never_outranks_an_attested_one()
    {
        Assert.True(Scorer.Score("zzzzzzzz", "en") <= 0.4);
        Assert.True(Scorer.Score("the", "en") >= 0.9);
    }

    /// <summary>
    /// S1 verify (spec 13 section 18.2): the scores equal the Swift formulas. Expected values come from an independent
    /// Python implementation of NGramScorer.swift over the same bundled lists (table in the PR).
    /// </summary>
    [Theory]
    [InlineData("hello", "en", 0.993467139037887)]
    [InlineData("the", "en", 1.0)]
    [InlineData("because", "en", 0.9990756405988261)]
    [InlineData("has", "en", 1.0)]
    [InlineData("Hello,", "en", 0.993467139037887)]
    [InlineData("ghbdsn", "en", 0.005692894874621209)]
    [InlineData("lfdfq", "en", 0.0029052225788118737)]
    [InlineData("dct", "en", 0.017085299772508226)]
    [InlineData("qxzvjk", "en", 0.0192672092655993)]
    [InlineData("helo", "en", 0.11421408257332853)]
    [InlineData("привіт", "uk", 0.9588622384879425)]
    [InlineData("так", "uk", 0.9778067425923029)]
    [InlineData("п'ять", "uk", 0.9205074820229713)]
    [InlineData("дякую", "uk", 0.9607521233209733)]
    [InlineData("Давай!", "uk", 0.9628131007818003)]
    [InlineData("руддщ", "uk", 0.03265334340880581)]
    [InlineData("рфі", "uk", 0.02242264386471371)]
    [InlineData("жцщфґк", "uk", 0.011990853771626035)]
    [InlineData("рфі учзшкшутсу ещ", "uk", 0.010981878744558379)]
    [InlineData("був ти тут", "uk", 0.9705951650432137)]
    public void Scores_equal_the_swift_formulas(string text, string language, double expected) =>
        Assert.Equal(expected, Scorer.Score(text, language), 12);
}
