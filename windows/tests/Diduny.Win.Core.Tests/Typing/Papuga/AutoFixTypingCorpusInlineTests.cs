using Diduny.Win.Core.Typing.Papuga;

namespace Diduny.Win.Core.Tests.Typing.Papuga;

// Port of: AutoFixTypingCorpusTests (Packages/PapugaKit/Tests/PapugaKitTests/AutoFixTypingCorpusTests.swift), the 11
// inline-table tests (the 10 category checks and test_positiveCorpusTargetsAreExplicitlyAttested are in CorpusTests).
// Tests on small explicit indexes run on FakeSpellChecker and fake layouts; tests on the bundled dictionaries and the
// default scorer need CorpusEnvironment (S1) and skip at run time until it exists.
public sealed class AutoFixTypingCorpusInlineTests
{
    private static readonly AutoFixWordEvaluator.Configuration Default = new();

    private static CorpusEnvironment RequireEnvironment()
    {
        var environment = CorpusEnvironment.TryCreate(out var reason);
        Assert.SkipWhen(environment is null, reason);
        return environment!;
    }

    private static ReplacementHistoryEntry ManualSwitch(int day, string original, string converted, string sourceId, string targetId, string? appId = null) =>
        new(ReplacementHistoryKind.ManualSwitch, original, converted, DateTimeOffset.FromUnixTimeSeconds(day * 86400L), sourceId, targetId, appId, verificationSucceeded: true);

    [Fact]
    public void Correct_words_remain_protected_with_trailing_punctuation()
    {
        var env = RequireEnvironment();
        var evaluator = env.Evaluator();
        foreach (var (from, to, words) in new[]
                 {
                     (env.Uk, env.En, new[] { "одягу", "інші", "бути", "рух", "так", "Привіт", "вже" }),
                     (env.En, env.Uk, new[] { "them", "fix", "too", "me" }),
                 })
        {
            foreach (var word in words)
            {
                foreach (var token in new[] { word, word + ",", word + ".", word + "?", word + "!", word + "))", "(" + word + ")" })
                {
                    var result = evaluator.Evaluate(token, from, [to], Default);
                    Assert.True(result.Disposition == AutoFixWordDisposition.SourceWord, $"{token}: {result.Disposition}");
                }
            }
        }
    }

    [Fact]
    public void Unsubstantiated_layout_typos_do_not_produce_compound_proposals()
    {
        var env = RequireEnvironment();
        var evaluator = env.Evaluator();
        foreach (var (from, to, words) in new[]
                 {
                     (env.Uk, env.En, new[] { "баксів)", "х-арду,", "чт", "бекенді", "тетси" }),
                     (env.En, env.Uk, new[] { "hono", "mvp", "qr", "->", "opps", "i;ve" }),
                 })
        {
            foreach (var word in words)
            {
                var result = evaluator.Evaluate(word, from, [to], Default with { Threshold = 0.5 });
                Assert.NotEqual(AutoFixWordDispositionKind.SuggestCompound, result.Disposition.Kind);
                Assert.Null(result.Replacement);
            }
        }
    }

    [Fact]
    public void Automatic_target_must_read_as_word()
    {
        var checker = new FakeSpellChecker().Known("en", 1000, "tv").Known("uk", 9000, "ще", "ну");
        checker.Learned.UnionWith([FakeSpellChecker.Key("tv", "en"), FakeSpellChecker.Key("ще", "uk"), FakeSpellChecker.Key("ну", "uk")]);
        bool Plausible(string word, string language) => AutoFixWordEvaluator.IsPlausibleAutomaticTarget(word, language, checker);

        // Field false fixes: `вп → dg`, `нєа, → y'f,`, `бре → ,ht`.
        Assert.False(Plausible("dg", "en"));
        Assert.False(Plausible("y'f,", "en"));
        Assert.False(Plausible(",ht", "en"));
        Assert.True(Plausible("tv", "en"));
        Assert.True(Plausible("i've", "en"));
        Assert.True(Plausible("роблю)", "uk"));
        Assert.False(Plausible("gktqhfqn", "en"));
    }

    [Fact]
    public void Undictionaried_layout_slip_needs_noise_source_and_word_like_target()
    {
        static bool Slip(string source, string candidate, double original, double mapped) =>
            AutoFixWordEvaluator.IsUndictionariedLayoutSlip(source, candidate, original, mapped);

        Assert.True(Slip("jycfqn", "онсайт", 0.01, 0.07));
        Assert.True(Slip("pfctnfgktyj", "засетаплено", 0.00, 0.14));
        Assert.True(Slip("gsczk", "пісял", 0.00, 0.01));
        Assert.False(Slip("афтер", "fanth", 0.048, 0.172));
        Assert.False(Slip("nginx", "тпштч", 0.01, 0.20));
        Assert.False(Slip("yfc", "нас", 0.00, 0.90));
        Assert.False(Slip("yffqce", "наайсу", 0.02, 0.03));
    }

    [Fact]
    public void Short_source_word_mapping_to_common_target_word_is_ambiguous()
    {
        var checker = new FakeSpellChecker().Known("uk", 9000, "ще", "ну");
        bool Ambiguous(string word, string candidate) => AutoFixWordEvaluator.IsAmbiguousShortSourceWord(word, candidate, "uk", checker);

        Assert.True(Ambiguous("ot", "ще"));
        Assert.True(Ambiguous("ye", "ну"));
        Assert.False(Ambiguous("ok", "щл"));
        Assert.False(Ambiguous("them", "еруь"));
        Assert.False(Ambiguous("ot,", "щеб"));
    }

    [Fact]
    public void Physical_punctuation_keys_still_convert_and_literal_edges_survive()
    {
        var env = RequireEnvironment();
        var evaluator = env.Evaluator();
        foreach (var (input, expected) in new[]
                 {
                     ("nt;", "теж"), ("levf.", "думаю"), (",hfnb", "брати"),
                     ("ghbdsn!", "привіт!"), ("(ghbdsn)", "(привіт)"), ("ghbdsn))", "привіт))"),
                 })
        {
            var result = evaluator.Evaluate(input, env.En, [env.Uk], Default);
            if (input == "nt;")
            {
                // те and теж are both real words: keep the existing suggestion path.
                Assert.Equal(expected, result.Selection?.Best.Candidate);
                Assert.True(result.Disposition.Kind is AutoFixWordDispositionKind.SuggestLayout or AutoFixWordDispositionKind.Replace, result.Disposition.ToString());
            }
            else
            {
                Assert.True(expected == result.Replacement?.Candidate, $"{input}: {result.Disposition}");
            }
        }
    }

    [Fact]
    public void Manual_phrase_evidence_improves_ranking_without_changing_correct_text()
    {
        var env = RequireEnvironment();
        var model = PapugaTestLayouts.NewModel();
        var evaluator = env.Evaluator(model);
        var before = evaluator.Evaluate("lfdfq", env.En, [env.Uk], Default).Selection;
        Assert.NotNull(before);
        model.ReplaceHistory([.. Enumerable.Range(0, 3).Select(day => ManualSwitch(day, "lfdfq dct ", "давай все ", env.En.Id, env.Uk.Id, "test.editor"))]);
        var after = evaluator.Evaluate("lfdfq", env.En, [env.Uk], Default).Selection;
        Assert.NotNull(after);
        Assert.True(after.Best.ScoreCandidate > before.Best.ScoreCandidate);
        Assert.Equal(AutoFixWordDisposition.SourceWord, evaluator.Evaluate("hello", env.En, [env.Uk], Default).Disposition);
    }

    [Fact]
    public void Same_script_layout_uses_verified_dictionary_evidence()
    {
        var checker = new FakeSpellChecker().Known("en", 1000, "hello").Known("fr", 1000, "avec");
        var evaluator = new AutoFixWordEvaluator(checker, new FakeScorer());

        // Like cross-script evidence, exact layout/dictionary evidence does not require the language identifier to
        // report an impossible margin of 1.
        var result = evaluator.Evaluate("qvec", PapugaTestLayouts.En, [PapugaTestLayouts.Fr], Default with { Threshold = 1 });
        Assert.True(result.Replacement?.Candidate == "avec", result.Disposition.ToString());
        Assert.Null(evaluator.Evaluate("hello", PapugaTestLayouts.En, [PapugaTestLayouts.Fr], Default).Replacement);
    }

    [Fact]
    public void Verified_context_resolves_layout_ambiguity_and_undo_retracts_it()
    {
        var model = PapugaTestLayouts.NewModel();
        var en = PapugaTestLayouts.En;
        var uk = PapugaTestLayouts.Uk;
        var ru = PapugaTestLayouts.Ru;
        var checker = new FakeSpellChecker().Known("uk", 1000, "сір").Known("ru", 1000, "сыр");
        var evaluator = new AutoFixWordEvaluator(checker, new FakeScorer(), model);
        AutoFixWordEvaluation Evaluate(string? context) => evaluator.Evaluate("csh", en, [ru, uk], Default, previousWord: context);

        Assert.Equal(AutoFixWordDisposition.SuggestLayout, Evaluate("ghbdsn").Disposition);
        var history = Enumerable.Range(0, 3).Select(day => ManualSwitch(day, "ghbdsn csh ", "привіт сір ", en.Id, uk.Id)).ToList();
        model.ReplaceHistory(history);
        Assert.Equal(uk.Id, Evaluate("ghbdsn").Replacement?.TargetId);
        Assert.Equal(AutoFixWordDisposition.SuggestLayout, Evaluate(null).Disposition);
        Assert.Equal(AutoFixWordDisposition.SuggestLayout, Evaluate("different").Disposition);

        var competing = Enumerable.Range(3, 3).Select(day => ManualSwitch(day, "ghbdsn csh ", "привыт сыр ", en.Id, ru.Id)).ToList();
        model.ReplaceHistory([.. history, .. competing]);
        Assert.Equal(AutoFixWordDisposition.SuggestLayout, Evaluate("ghbdsn").Disposition);

        model.ReplaceHistory(history);
        history.Add(new ReplacementHistoryEntry(ReplacementHistoryKind.AutoFixUndone, "csh", "сір", DateTimeOffset.FromUnixTimeSeconds(300000), en.Id));
        model.ReplaceHistory(history);
        Assert.Equal(AutoFixWordDisposition.SuggestLayout, Evaluate("ghbdsn").Disposition);
    }

    [Fact]
    public void Unverified_third_layout_does_not_hide_verified_ukrainian_word()
    {
        var env = RequireEnvironment();
        var result = env.Evaluator().Evaluate("ghbdsn", env.En, [PapugaTestLayouts.Ru, env.Uk], Default);
        Assert.True(result.Replacement?.Candidate == "привіт", result.Disposition.ToString());
        Assert.Equal(env.Uk.Id, result.Replacement?.TargetId);
    }

    [Fact]
    public void Learned_abbreviation_is_not_replaced_by_frequent_ukrainian_word()
    {
        var env = RequireEnvironment();
        var checker = CorpusEnvironment.SpellCheckerWithLearned(new Dictionary<string, IReadOnlyList<string>> { ["en"] = ["yt", "vtys", "wt"] });
        Assert.SkipWhen(checker is null, CorpusEnvironment.PendingReason);
        var evaluator = new AutoFixWordEvaluator(checker!, env.Scorer);
        foreach (var word in new[] { "yt", "vtys", "wt" })
        {
            var result = evaluator.Evaluate(word, env.En, [env.Uk], Default);
            Assert.Equal(AutoFixWordDisposition.SourceWord, result.Disposition);
            Assert.Null(result.Replacement);
        }
    }
}
