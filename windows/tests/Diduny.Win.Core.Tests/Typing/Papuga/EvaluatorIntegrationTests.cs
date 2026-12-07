using Diduny.Win.Core.Typing.Papuga.Spelling;
using Diduny.Win.Core.Typing;
using Diduny.Win.Core.Typing.Papuga;

namespace Diduny.Win.Core.Tests.Typing.Papuga;

/// <summary>Mac <c>mapper.convert</c> between two test layouts by KLID.</summary>
internal static class TestMapping
{
    public static string Convert(string text, LayoutInfo from, LayoutInfo to) => CharacterMapper.Convert(text, from.Map, to.Map);

    /// <summary>
    /// The score half of the Mac scoring tests. Mac: the raw AppleNL backend; Windows has no AppleNL (spec 13 section 4.5),
    /// so the decision uses S1's NGramScorer and runs only once S1 is merged.
    /// </summary>
    public static ILanguageScorer RequireS1Scorer()
    {
        var environment = CorpusEnvironment.TryCreate(out var reason);
        Assert.SkipWhen(environment is null, reason);
        return environment!.Scorer;
    }

    /// <summary>Words the Windows n-gram scorer does not know (a proper name missing from the frequency list scores
    /// under the 0.4 unknown-word cap, spec 13 section 4.1), so the Mac AppleNL scoring half cannot hold for them.</summary>
    public static readonly IReadOnlySet<string> NGramUnknownWords = new HashSet<string>(StringComparer.Ordinal) { "юрій" };

    public const string Q73 = "Q73: no n-gram model for this language on Windows (Mac AppleNL scored it; spec 13 section 4.5)";
}

// Port of: AutoFixScoringIntegrationTests (Packages/PapugaKit/Tests/PapugaKitTests/AutoFixScoringIntegrationTests.swift),
// 8 tests. Mac layouts → fake Windows layouts; the mapping halves run now, the score halves after S1.
public sealed class AutoFixScoringIntegrationTests
{
    private static readonly (string Typed, string Expected, bool ExpectedFix)[] PositiveUkrainianCases =
    [
        ("jgf", "опа", true),
        (".hsq", "юрій", true),
        (",ed nb nen", "був ти тут", true),
        ("ghbdsn", "привіт", true),
    ];

    private static readonly (string Typed, string Expected, bool ExpectedFix)[] NegativeCases =
    [
        ("hello world", "руддщ цщкдв", false),
    ];

    private static void AssertScoringDecision((string Typed, string Expected, bool ExpectedFix)[] cases)
    {
        var en = PapugaTestLayouts.En;
        var uk = PapugaTestLayouts.Uk;
        var candidates = cases.Select(tc => TestMapping.Convert(tc.Typed, en, uk)).ToList();
        for (var i = 0; i < cases.Length; i++)
        {
            Assert.Equal(cases[i].Expected.ToLowerInvariant(), candidates[i].ToLowerInvariant());
        }

        var scorer = TestMapping.RequireS1Scorer();
        for (var i = 0; i < cases.Length; i++)
        {
            if (TestMapping.NGramUnknownWords.Contains(cases[i].Expected))
            {
                continue;
            }

            var scoreOriginal = scorer.Score(cases[i].Typed, "en");
            var scoreCandidate = scorer.Score(candidates[i], "uk");
            var adjustment = ProtectedLexiconPredictionScorer.Adjustment(cases[i].Typed, candidates[i], scoreCandidate, 0.4);
            Assert.Equal(cases[i].ExpectedFix, AutoFixDecision.ShouldReplace(scoreOriginal, adjustment.AdjustedCandidateScore, adjustment.AdjustedThreshold));
        }
    }

    private static bool RawSingleTokenDecision(ILanguageScorer scorer, string original, string candidate, double threshold = 0.3) =>
        AutoFixDecision.ShouldReplace(scorer.Score(original, "en"), scorer.Score(candidate, "uk"), threshold);

    private static bool GuardedSingleTokenDecision(ILanguageScorer scorer, string original, string candidate, double threshold = 0.3)
    {
        if (AutoFixDecision.IsCorrectlySpelled(original, "en"))
        {
            return false;
        }

        var typo = AutoFixDecision.SpellingTypoGuardAssessmentFor(original, candidate, "en", minWordLength: 4, maxEditDistance: 1);
        return !typo.ShouldSuppressAutoReplace && RawSingleTokenDecision(scorer, original, candidate, threshold);
    }

    [Fact]
    public void Ukrainian_positive_cases_fix() => AssertScoringDecision(PositiveUkrainianCases);

    [Fact]
    public void Negative_cases_dont_fix() => AssertScoringDecision(NegativeCases);

    [Fact]
    public void Punctuation_led_phrase_becomes_immediate_layout_incident_proposal()
    {
        string[] originals = ["][", "vf'", ",enb"];
        string[] expected = ["їх", "має", "бути"];
        var tracker = new LayoutIncidentTracker();
        for (var i = 0; i < originals.Length; i++)
        {
            var candidate = TestMapping.Convert(originals[i], PapugaTestLayouts.En, PapugaTestLayouts.Uk);
            Assert.Equal(expected[i], candidate);
            var assessment = PhraseLayoutPolicy.Assess(
                originals[i],
                candidate,
                "en",
                "uk",
                PapugaTestLayouts.UkId,
                isAmbiguous: false,
                (word, language) => language == "en" ? word == "][" : expected.Contains(word));
            Assert.Equal(new PhraseTokenAssessment.LayoutCandidate(PapugaTestLayouts.UkId), assessment);
            tracker.Append(new LayoutIncidentToken(originals[i], candidate, " ", PapugaTestLayouts.UkId, LayoutIncidentEvidence.Strong));
        }

        Assert.Equal("][ vf' ,enb", tracker.OriginalBody);
        Assert.Equal("їх має бути", tracker.CandidateBody);

        var scorer = TestMapping.RequireS1Scorer();
        Assert.Equal(
            LayoutIncidentDecision.Replace,
            LayoutIncidentTracker.RunVerdict(scorer.Score(tracker.OriginalBody, "en"), scorer.Score(tracker.CandidateBody, "uk"), 0.35, 0.22, hasContradiction: false));
    }

    [Fact]
    public void Selenide_selectors_phrase_becomes_layout_incident_proposal()
    {
        string[] originals = ["іудутшву", "іудусещкі"];
        string[] expected = ["selenide", "selectors"];
        var tracker = new LayoutIncidentTracker();
        for (var i = 0; i < originals.Length; i++)
        {
            var candidate = TestMapping.Convert(originals[i], PapugaTestLayouts.Uk, PapugaTestLayouts.En);
            Assert.Equal(expected[i], candidate);
            tracker.Append(new LayoutIncidentToken(originals[i], candidate, " ", PapugaTestLayouts.EnId, LayoutIncidentEvidence.Strong));
        }

        Assert.Equal("іудутшву іудусещкі", tracker.OriginalBody);
        Assert.Equal("selenide selectors", tracker.CandidateBody);

        var scorer = TestMapping.RequireS1Scorer();
        Assert.Equal(
            LayoutIncidentDecision.Propose,
            LayoutIncidentTracker.RunVerdict(
                scorer.Score(tracker.OriginalBody, "uk"),
                scorer.Score(tracker.CandidateBody, "en"),
                0.35,
                0.22,
                hasContradiction: false,
                hasUnanimousDictionarySupport: true));
    }

    [Fact]
    public void Control_character_prefixed_physical_input_still_maps_to_zaraz()
    {
        var source = AutoFixKeyEventText.Sanitized("\u0010pfhfp");
        var candidate = TestMapping.Convert(source, PapugaTestLayouts.En, PapugaTestLayouts.Uk);
        Assert.Equal("pfhfp", source);
        Assert.Equal("зараз", candidate);

        var scorer = TestMapping.RequireS1Scorer();
        Assert.True(AutoFixDecision.ShouldReplace(scorer.Score(source, "en"), scorer.Score(candidate, "uk"), 0.35));
    }

    /// <summary>Mac: documents an AppleNL false positive (`world` → `цщкдв` reads as Ukrainian). The Windows n-gram scorer
    /// caps unseen words at 0.4 (spec 13 section 4.1), so this AppleNL-only failure mode is not expected to reproduce.</summary>
    [Fact(Skip = "AppleNL-only behaviour (Mac AppleNLScorer, not ported: spec 13 sections 0.2, 4.5)")]
    public void Known_false_positive_world_remap()
    {
        var candidate = TestMapping.Convert("world", PapugaTestLayouts.En, PapugaTestLayouts.Uk);
        Assert.Equal("цщкдв", candidate);
        var scorer = TestMapping.RequireS1Scorer();
        var scoreEn = scorer.Score("world", "en");
        var scoreUk = scorer.Score("цщкдв", "uk");
        Assert.True(scoreUk > scoreEn);
        Assert.True(AutoFixDecision.ShouldReplace(scoreEn, scoreUk, 0.4));
    }

    [Fact]
    public void Single_letter_english_typos_do_not_auto_fix_to_cyrillic()
    {
        var originals = new[] { "fster", "wrold", "hellp" };
        var candidates = originals.Select(o => TestMapping.Convert(o, PapugaTestLayouts.En, PapugaTestLayouts.Uk)).ToList();
        var scorer = TestMapping.RequireS1Scorer();
        Assert.SkipWhen(AutoFixDecision.SystemSpelling is null, "Pending S1: AutoFixDecision.SystemSpelling (Hunspell)");
        for (var i = 0; i < originals.Length; i++)
        {
            // Mac AppleNL scores "аіеук" above "fster", so the raw decision fixes it and only the guard stops it. The
            // Windows n-gram scorer (spec 13 section 4.1) already keeps it (0.017 vs 0.049); the guarded half still holds.
            Assert.False(GuardedSingleTokenDecision(scorer, originals[i], candidates[i]), originals[i]);
        }
    }

    [Fact]
    public void Typo_guard_does_not_block_true_wrong_layout_word()
    {
        var candidate = TestMapping.Convert("ghbdsn", PapugaTestLayouts.En, PapugaTestLayouts.Uk);
        Assert.Equal("привіт", candidate);
        var scorer = TestMapping.RequireS1Scorer();
        Assert.SkipWhen(AutoFixDecision.SystemSpelling is null, "Pending S1: AutoFixDecision.SystemSpelling (Hunspell)");
        Assert.True(GuardedSingleTokenDecision(scorer, "ghbdsn", candidate));
    }
}

// Port of: MultiLanguageMappingTests (Packages/PapugaKit/Tests/PapugaKitTests/MultiLanguageMappingTests.swift), 16 tests,
// over fake Windows layouts (Russian 00000419, German 00000407, French 0000040C).
public sealed class MultiLanguageMappingTests
{
    private static void AssertConvert(string input, LayoutInfo from, LayoutInfo to, string expected) =>
        Assert.Equal(expected.ToLowerInvariant(), TestMapping.Convert(input, from, to).ToLowerInvariant());

    [Fact]
    public void RU_privet_from_EN_ghbdtn() => AssertConvert("ghbdtn", PapugaTestLayouts.En, PapugaTestLayouts.Ru, "привет");

    [Fact]
    public void RU_mir_from_EN_vbh() => AssertConvert("vbh", PapugaTestLayouts.En, PapugaTestLayouts.Ru, "мир");

    [Fact]
    public void RU_mama_from_EN_vfvf() => AssertConvert("vfvf", PapugaTestLayouts.En, PapugaTestLayouts.Ru, "мама");

    [Fact]
    public void RU_spasibo_from_EN_punct_chain() => AssertConvert("cgfcb,j", PapugaTestLayouts.En, PapugaTestLayouts.Ru, "спасибо");

    [Fact]
    public void RU_phrase_byl_li_ti_tut() => AssertConvert(",sk kb ns nen", PapugaTestLayouts.En, PapugaTestLayouts.Ru, "был ли ты тут");

    [Fact]
    public void RU_round_trip_preserves_text()
    {
        var toRu = TestMapping.Convert("ghbdtn", PapugaTestLayouts.En, PapugaTestLayouts.Ru);
        Assert.Equal("ghbdtn", TestMapping.Convert(toRu, PapugaTestLayouts.Ru, PapugaTestLayouts.En));
    }

    [Fact]
    public void DE_zwei_from_EN_ywei() => AssertConvert("ywei", PapugaTestLayouts.En, PapugaTestLayouts.De, "zwei");

    [Fact]
    public void DE_zauber_from_EN_yauber() => AssertConvert("yauber", PapugaTestLayouts.En, PapugaTestLayouts.De, "zauber");

    [Fact]
    public void DE_yacht_from_EN_zacht() => AssertConvert("zacht", PapugaTestLayouts.En, PapugaTestLayouts.De, "yacht");

    [Fact]
    public void FR_azur_from_EN_qwur() => AssertConvert("qwur", PapugaTestLayouts.En, PapugaTestLayouts.Fr, "azur");

    [Fact]
    public void FR_a_from_EN_q() => AssertConvert("q", PapugaTestLayouts.En, PapugaTestLayouts.Fr, "a");

    [Fact]
    public void FR_z_from_EN_w() => AssertConvert("w", PapugaTestLayouts.En, PapugaTestLayouts.Fr, "z");

    [Fact]
    public void FR_q_from_EN_a() => AssertConvert("a", PapugaTestLayouts.En, PapugaTestLayouts.Fr, "q");

    [Fact]
    public void FR_round_trip_preserves_text()
    {
        var toFr = TestMapping.Convert("qwur", PapugaTestLayouts.En, PapugaTestLayouts.Fr);
        Assert.Equal("qwur", TestMapping.Convert(toFr, PapugaTestLayouts.Fr, PapugaTestLayouts.En));
    }

    [Fact]
    public void RU_to_EN_reverse_privet() => AssertConvert("привет", PapugaTestLayouts.Ru, PapugaTestLayouts.En, "ghbdtn");

    [Fact]
    public void UA_to_EN_reverse_juriy() => AssertConvert("юрій", PapugaTestLayouts.Uk, PapugaTestLayouts.En, ".hsq");
}

// Port of: MultiLanguageScoringIntegrationTests (Packages/PapugaKit/Tests/PapugaKitTests/MultiLanguageScoringIntegrationTests.swift),
// 4 tests. The mapping halves run now; the score halves after S1; Russian scores need a model Windows does not have (Q73).
public sealed class MultiLanguageScoringIntegrationTests
{
    private static void AssertScoringDecision(string typed, string expected, LayoutInfo from, LayoutInfo to, bool expectedFix, bool checkMapping = true)
    {
        var candidate = TestMapping.Convert(typed, from, to);
        if (checkMapping)
        {
            Assert.Equal(expected.ToLowerInvariant(), candidate.ToLowerInvariant());
        }

        var scorer = TestMapping.RequireS1Scorer();
        Assert.Equal(expectedFix, AutoFixDecision.ShouldReplace(scorer.Score(typed, from.LanguageTag), scorer.Score(candidate, to.LanguageTag), 0.3));
    }

    [Fact]
    public void Russian_positive()
    {
        foreach (var (typed, expected) in new[] { ("ghbdtn", "привет"), ("cgfcb,j", "спасибо"), (",sk kb ns nen", "был ли ты тут") })
        {
            Assert.Equal(expected, TestMapping.Convert(typed, PapugaTestLayouts.En, PapugaTestLayouts.Ru));
        }

        Assert.Skip(TestMapping.Q73);
    }

    [Fact]
    public void Ukrainian_positive()
    {
        (string, string)[] cases = [(".hsq", "юрій"), (",ed nb nen", "був ти тут"), ("ghbdsn", "привіт"), ("df;kbdj", "важливо")];
        foreach (var (typed, expected) in cases)
        {
            Assert.Equal(expected, TestMapping.Convert(typed, PapugaTestLayouts.En, PapugaTestLayouts.Uk));
        }

        foreach (var (typed, expected) in cases.Where(c => !TestMapping.NGramUnknownWords.Contains(c.Item2)))
        {
            AssertScoringDecision(typed, expected, PapugaTestLayouts.En, PapugaTestLayouts.Uk, expectedFix: true);
        }
    }

    [Fact]
    public void English_from_ukrainian_positive()
    {
        (string, string)[] cases = [("црут", "when"), ("црут ш вщ еру ьшіефслуеі", "when i do the mistackets")];
        foreach (var (typed, expected) in cases)
        {
            Assert.Equal(expected, TestMapping.Convert(typed, PapugaTestLayouts.Uk, PapugaTestLayouts.En));
        }

        foreach (var (typed, expected) in cases)
        {
            AssertScoringDecision(typed, expected, PapugaTestLayouts.Uk, PapugaTestLayouts.En, expectedFix: true);
        }
    }

    [Fact]
    public void English_phrases_not_autofixed()
    {
        Assert.Equal("руддщ цщкдв", TestMapping.Convert("hello world", PapugaTestLayouts.En, PapugaTestLayouts.Ru));

        // EN.thank_you_UA: only the decision matters (the Mac fixture's expected text is a placeholder).
        AssertScoringDecision("thank you very much", string.Empty, PapugaTestLayouts.En, PapugaTestLayouts.Uk, expectedFix: false, checkMapping: false);

        // EN.hello_world_RU scores Russian.
        Assert.Skip(TestMapping.Q73);
    }
}

// Port of: MultiLanguageScorerTests (Packages/PapugaKit/Tests/PapugaKitTests/MultiLanguageScorerTests.swift), 1 test.
public sealed class MultiLanguageScorerTests
{
    /// <summary>Mac: AppleNL ranks 12 languages. Windows scores only en and uk (n-gram) and 0 for the rest (Q73), so the
    /// cross-language ranking cannot hold; the en/uk pairs are checked once S1 is merged.</summary>
    [Fact]
    public void All_languages()
    {
        var scorer = TestMapping.RequireS1Scorer();
        Assert.True(scorer.Score("Україна та Київ — столиця", "uk") > scorer.Score("Україна та Київ — столиця", "en"));
        Assert.True(scorer.Score("The quick brown fox jumps over the lazy dog", "en") > scorer.Score("The quick brown fox jumps over the lazy dog", "uk"));
        Assert.Skip(TestMapping.Q73 + ": ru, de, fr, es, it, pl, pt, tr, nl, cs not ranked");
    }
}
