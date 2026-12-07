using Diduny.Win.Core.Typing.Papuga.Spelling;
using Diduny.Win.Core.Typing.Papuga;

namespace Diduny.Win.Core.Tests.Typing.Papuga;

// Port of: AutoFixDecisionTests (Packages/PapugaKit/Tests/PapugaKitTests/AutoFixDecisionTests.swift), 36 tests.
// Windows: word boundaries are scan codes (Space 0x39, Enter 0x1C, Tab 0x0F); the layout language comes from the LANGID
// of a KLID instead of a TIS source id; isCorrectlySpelled needs S1's dictionaries.
public sealed class AutoFixDecisionTests
{
    private static Func<string, string, bool> Known(bool value) => (_, _) => value;

    private static Func<string, string, IReadOnlyList<string>> Guesses(params string[] guesses) => (_, _) => guesses;

    [Fact]
    public void Mapped_spelling_status_fails_closed_until_candidate_is_known_correct()
    {
        Assert.True(AutoFixDecision.ShouldSuppressLayoutReplacement(MappedSpellingStatus.Unavailable));
        Assert.True(AutoFixDecision.ShouldSuppressLayoutReplacement(MappedSpellingStatus.Misspelled));
        Assert.False(AutoFixDecision.ShouldSuppressLayoutReplacement(MappedSpellingStatus.Correct));
    }

    [Fact]
    public void Compound_layout_spelling_suggestion_requires_mapped_typo()
    {
        Assert.Equal("привіт", AutoFixDecision.CompoundLayoutSpellingSuggestion("привчт", "uk", Known(true), Guesses("привіт", "привітання")));
        Assert.Null(AutoFixDecision.CompoundLayoutSpellingSuggestion("привіт", "uk", Known(false), Guesses("привітання")));
    }

    [Fact]
    public void ShouldSkip_short_word()
    {
        Assert.Equal(AutoFixDecision.SkipReason.TooShort, AutoFixDecision.ShouldSkipWord("a"));
        Assert.Null(AutoFixDecision.ShouldSkipWord("ab"));
        Assert.Null(AutoFixDecision.ShouldSkipWord("abc"));
    }

    [Fact]
    public void ShouldSkip_word_with_digits()
    {
        Assert.Equal(AutoFixDecision.SkipReason.ContainsDigits, AutoFixDecision.ShouldSkipWord("test123"));
        Assert.Equal(AutoFixDecision.SkipReason.ContainsDigits, AutoFixDecision.ShouldSkipWord("2fast"));
    }

    [Fact]
    public void ShouldSkip_word_with_forbidden_chars()
    {
        Assert.Equal(AutoFixDecision.SkipReason.ContainsForbiddenChars, AutoFixDecision.ShouldSkipWord("user@host"));
        Assert.Equal(AutoFixDecision.SkipReason.ContainsForbiddenChars, AutoFixDecision.ShouldSkipWord("https://x"));
        Assert.Equal(AutoFixDecision.SkipReason.ContainsForbiddenChars, AutoFixDecision.ShouldSkipWord("hostname.com"));
        Assert.Equal(AutoFixDecision.SkipReason.ContainsForbiddenChars, AutoFixDecision.ShouldSkipWord("#hashtag"));
        Assert.Equal(AutoFixDecision.SkipReason.ContainsForbiddenChars, AutoFixDecision.ShouldSkipWord("$variable"));
    }

    [Fact]
    public void ShouldSkip_allows_leading_dot_for_layout_mapped_words()
    {
        Assert.Null(AutoFixDecision.ShouldSkipWord(".hsq"));
        Assert.Null(AutoFixDecision.ShouldSkipWord("path/to"));
    }

    [Fact]
    public void ShouldSkip_passes_normal_words()
    {
        Assert.Null(AutoFixDecision.ShouldSkipWord("hello"));
        Assert.Null(AutoFixDecision.ShouldSkipWord("привіт"));
        Assert.Null(AutoFixDecision.ShouldSkipWord("юрій"));
    }

    [Fact]
    public void ShouldReplace_only_when_margin_met()
    {
        Assert.True(AutoFixDecision.ShouldReplace(0.1, 0.6, 0.4));
        Assert.True(AutoFixDecision.ShouldReplace(0.0, 0.4, 0.4));
        Assert.False(AutoFixDecision.ShouldReplace(0.5, 0.6, 0.4));
        Assert.False(AutoFixDecision.ShouldReplace(0.6, 0.5, 0.0));
    }

    [Fact]
    public void ShouldBypassLayoutIncidentGrace_only_for_displayed_hundred_percent_confidence()
    {
        Assert.True(AutoFixDecision.ShouldBypassLayoutIncidentGrace(1));
        Assert.True(AutoFixDecision.ShouldBypassLayoutIncidentGrace(0.995));
        Assert.False(AutoFixDecision.ShouldBypassLayoutIncidentGrace(0.994));
    }

    [Fact]
    public void ShouldSuggestPhraseLayoutMistake_for_cyrillic_to_english_phrase() =>
        Assert.True(AutoFixDecision.ShouldSuggestPhraseLayoutMistake("вщ цу рфму ф екфтіскшиешщт", "do we have a transcription", "en", 0.97));

    [Fact]
    public void ShouldSuggestPhraseLayoutMistake_does_not_fire_for_single_word() =>
        Assert.False(AutoFixDecision.ShouldSuggestPhraseLayoutMistake("црут", "when", "en", 0.97));

    [Fact]
    public void ShouldSuggestSingleTokenLayoutMistake_for_latin_to_ukrainian_word() =>
        Assert.True(AutoFixDecision.ShouldSuggestSingleTokenLayoutMistake("yjhbfkbpe.", "нормалізуй", "uk", 0.91));

    [Fact]
    public void ShouldSuggestSingleTokenLayoutMistake_for_cyrillic_to_english_word() =>
        Assert.True(AutoFixDecision.ShouldSuggestSingleTokenLayoutMistake("тщкьфдшяу", "normalize", "en", 0.91));

    [Fact]
    public void ShouldSuggestSingleTokenLayoutMistake_rejects_same_script_typos() =>
        Assert.False(AutoFixDecision.ShouldSuggestSingleTokenLayoutMistake("normlaize", "normalize", "en", 0.91));

    [Fact]
    public void IsWordBoundary_for_whitespace_keycodes()
    {
        Assert.True(AutoFixDecision.IsWordBoundary(0x39, " "));
        Assert.True(AutoFixDecision.IsWordBoundary(0x1C, "\n"));
        Assert.True(AutoFixDecision.IsWordBoundary(0x0F, "\t"));
    }

    [Fact]
    public void IsWordBoundary_false_for_punctuation()
    {
        Assert.False(AutoFixDecision.IsWordBoundary(0x34, "."));
        Assert.False(AutoFixDecision.IsWordBoundary(0x33, ","));
        Assert.False(AutoFixDecision.IsWordBoundary(0x27, ";"));
        Assert.False(AutoFixDecision.IsWordBoundary(0x27, ":"));
        Assert.False(AutoFixDecision.IsWordBoundary(0x35, "?"));
    }

    [Fact]
    public void IsWordBoundary_false_for_letters()
    {
        Assert.False(AutoFixDecision.IsWordBoundary(0x1E, "a"));
        Assert.False(AutoFixDecision.IsWordBoundary(0x1F, "ы"));
    }

    [Fact]
    public void IsInAllowlist_case_insensitive()
    {
        string[] allowlist = ["Foo", "лето", "MyVar"];
        Assert.True(AutoFixDecision.IsInAllowlist("foo", allowlist));
        Assert.True(AutoFixDecision.IsInAllowlist("FOO", allowlist));
        Assert.True(AutoFixDecision.IsInAllowlist("Лето", allowlist));
        Assert.True(AutoFixDecision.IsInAllowlist("myvar", allowlist));
        Assert.False(AutoFixDecision.IsInAllowlist("bar", allowlist));
    }

    [Fact]
    public void IsInAllowlist_empty_list() => Assert.False(AutoFixDecision.IsInAllowlist("anything", []));

    [Fact]
    public void IsInAllowlist_ignores_empty_and_punctuation_only_words()
    {
        Assert.False(AutoFixDecision.IsInAllowlist(string.Empty, ["foo"]));
        Assert.False(AutoFixDecision.IsInAllowlist("...", ["!!!"]));
    }

    [Fact]
    public void IsInAllowlist_matches_when_the_typed_word_carries_edge_punctuation()
    {
        string[] stored = [BufferedToken.NormalizedCore(".hsq")];
        Assert.Equal(["hsq"], stored);
        Assert.True(AutoFixDecision.IsInAllowlist(".hsq", stored));
        Assert.True(AutoFixDecision.IsInAllowlist("hsq,", stored));
        Assert.True(AutoFixDecision.IsInAllowlist("(hsq)", stored));
        Assert.True(AutoFixDecision.IsInAllowlist("«HSQ»", stored));
        Assert.False(AutoFixDecision.IsInAllowlist("hsqx", stored));
    }

    [Fact]
    public void IsInAllowlist_matches_legacy_unnormalized_entries()
    {
        Assert.True(AutoFixDecision.IsInAllowlist("hsq", [".hsq"]));
        Assert.True(AutoFixDecision.IsInAllowlist(".hsq", [".hsq"]));
    }

    [Fact]
    public void IsInAllowlist_preserves_internal_punctuation()
    {
        Assert.True(AutoFixDecision.IsInAllowlist("C++", ["C++"]));
        Assert.False(AutoFixDecision.IsInAllowlist("C", ["C++"]));
        Assert.True(AutoFixDecision.IsInAllowlist("п'ять", ["п'ять"]));
    }

    [Fact(Skip = "Needs S1 spelling data (HybridSpellChecker as AutoFixDecision.SystemSpelling)")]
    public void IsCorrectlySpelled_recognises_real_words_in_each_language()
    {
        Assert.True(AutoFixDecision.IsCorrectlySpelled("faster", "en"));
        Assert.True(AutoFixDecision.IsCorrectlySpelled("hello", "en"));
        Assert.False(AutoFixDecision.IsCorrectlySpelled("ghbdsn", "en"));
        Assert.False(AutoFixDecision.IsCorrectlySpelled("nmrybr", "en"));
    }

    [Fact]
    public void SpellingTypoGuard_suppresses_single_letter_english_typo()
    {
        var assessment = AutoFixDecision.SpellingTypoGuardAssessmentFor("fster", "аіеук", "en", 4, 1, Known(false), Guesses("faster"));
        Assert.True(assessment.ShouldSuppressAutoReplace);
        Assert.Equal("faster", assessment.Suggestion);
        Assert.Equal(1, assessment.EditDistance);
    }

    [Fact]
    public void SpellingConfidence_normalizes_edit_distance_by_longer_word() =>
        Assert.Equal(0.90, AutoFixDecision.SpellingConfidence("everithing", "everything", 1), 4);

    [Fact]
    public void SpellingTypoGuard_suppresses_adjacent_letter_swap()
    {
        var assessment = AutoFixDecision.SpellingTypoGuardAssessmentFor("wrold", "цкщдв", "en", 4, 1, Known(false), Guesses("world"));
        Assert.True(assessment.ShouldSuppressAutoReplace);
        Assert.Equal("world", assessment.Suggestion);
        Assert.Equal(1, assessment.EditDistance);
    }

    [Fact]
    public void SpellingTypoGuard_suppresses_ukrainian_typo()
    {
        var assessment = AutoFixDecision.SpellingTypoGuardAssessmentFor("важлво", "df;kdj", "uk", 4, 1, Known(false), Guesses("важливо"));
        Assert.True(assessment.ShouldSuppressAutoReplace);
        Assert.Equal("важливо", assessment.Suggestion);
        Assert.Equal(1, assessment.EditDistance);
    }

    [Fact]
    public void SpellingTypoGuard_does_not_suppress_classic_wrong_layout_gibberish()
    {
        var assessment = AutoFixDecision.SpellingTypoGuardAssessmentFor("ghbdsn", "привіт", "en", 4, 1, Known(false), Guesses());
        Assert.False(assessment.ShouldSuppressAutoReplace);
        Assert.Null(assessment.Suggestion);
        Assert.Null(assessment.EditDistance);
    }

    [Fact]
    public void SpellingTypoGuard_respects_min_word_length()
    {
        var defaultLength = AutoFixDecision.SpellingTypoGuardAssessmentFor("teh", "еур", "en", 4, 1, Known(false), Guesses("the"));
        var shorterLength = AutoFixDecision.SpellingTypoGuardAssessmentFor("teh", "еур", "en", 3, 1, Known(false), Guesses("the"));
        Assert.False(defaultLength.ShouldSuppressAutoReplace);
        Assert.True(shorterLength.ShouldSuppressAutoReplace);
    }

    [Fact]
    public void SpellingTypoGuard_requires_cross_script_candidate() =>
        Assert.False(AutoFixDecision.SpellingTypoGuardAssessmentFor("fster", "faster", "en", 4, 1, Known(false), Guesses("faster")).ShouldSuppressAutoReplace);

    [Fact]
    public void PhraseGuard_suppresses_yoy_marge_to_cyrillic_proposal() =>
        Assert.True(AutoFixDecision.ShouldSuppressPhraseAutoReplace(
            "yoy marge to", "нщн ьфкпу ещ", "en", "uk", [], (word, _) => word.ToLowerInvariant() is "yoy" or "marge" or "to"));

    [Fact]
    public void PhraseGuard_suppresses_protected_english_phrase_but_allows_genuine_wrong_layout() =>
        Assert.True(AutoFixDecision.ShouldSuppressPhraseAutoReplace(
            "supplier directory alli tests", "ігзздшук вшкусещкн фддш еуіеі", "en", "uk", [], Known(true)));

    [Fact]
    public void PhraseGuard_does_not_suppress_true_wrong_layout_ukrainian_phrase() =>
        Assert.False(AutoFixDecision.ShouldSuppressPhraseAutoReplace(",ed nb nen", "був ти тут", "en", "uk", [], Known(false)));

    [Fact]
    public void PhraseGuard_does_not_suppress_cyrillic_to_english_phrase() =>
        Assert.False(AutoFixDecision.ShouldSuppressPhraseAutoReplace("црут ш вщ еру ьшіефслуеі", "when i do the mistackets", "uk", "en", []));

    /// <summary>Mac TIS ids become Windows KLIDs / HKLs (LANGID in the low word).</summary>
    [Fact]
    public void LanguageHint_recognises_known_layouts()
    {
        Assert.Equal("uk", AutoFixDecision.LanguageHintForLayoutId("00020422"));
        Assert.Equal("ru", AutoFixDecision.LanguageHintForLayoutId("00000419"));
        Assert.Equal("en", AutoFixDecision.LanguageHintForLayoutId("00000409"));
        Assert.Equal("de", AutoFixDecision.LanguageHintForLayoutId("00000407"));
        Assert.Equal(string.Empty, AutoFixDecision.LanguageHintForLayoutId("000003FF"));
        Assert.Equal("nl", AutoFixDecision.LanguageHintForLayoutId("00000413"));
        Assert.Equal("pt", AutoFixDecision.LanguageHintForLayoutId("00000816"));
        Assert.Equal("uk", AutoFixDecision.LanguageHintForLayoutId("FFFFFFFFF0A80422"));
    }
}
