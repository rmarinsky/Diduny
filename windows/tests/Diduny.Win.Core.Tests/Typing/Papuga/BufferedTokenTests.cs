using Diduny.Win.Core.Settings;
using Diduny.Win.Core.Typing.Papuga;

namespace Diduny.Win.Core.Tests.Typing.Papuga;

// Port of: BufferedTokenTests (Packages/PapugaKit/Tests/PapugaKitTests/BufferedTokenTests.swift), 12 tests.
public sealed class BufferedTokenTests
{
    private static int Graphemes(string text) => new System.Globalization.StringInfo(text).LengthInTextElements;

    [Fact]
    public void Splits_provisional_edge_punctuation_without_touching_internal_periods()
    {
        var quoted = new BufferedToken("“можі?”", [1, 2, 3, 4, 5, 6, 7]);
        Assert.Equal("“", quoted.LeadingEdge);
        Assert.Equal("можі", quoted.Core);
        Assert.Equal("?”", quoted.TrailingEdge);

        var domain = new BufferedToken("yoy.fyi,");
        Assert.Equal(string.Empty, domain.LeadingEdge);
        Assert.Equal("yoy.fyi", domain.Core);
        Assert.Equal(",", domain.TrailingEdge);

        Assert.Equal("-re-entry-", new BufferedToken("-re-entry-").Core);
        Assert.Equal("don't", new BufferedToken("don't").Core);
    }

    [Fact]
    public void Core_replacement_preserves_comma_period_and_smart_quotes()
    {
        Assert.Equal("може,", new BufferedToken("можі,").ReplacementPlan("може", " ", ReplacementInterpretationReason.CustomRule).RenderedReplacement);
        Assert.Equal("налаштуванні.", new BufferedToken("налащтуванні.").ReplacementPlan("налаштуванні", " ", ReplacementInterpretationReason.SameLanguageSpelling).RenderedReplacement);
        Assert.Equal("Unfortunately,", new BufferedToken("Unfortunatly,").ReplacementPlan("Unfortunately", " ", ReplacementInterpretationReason.SameLanguageSpelling).RenderedReplacement);
        Assert.Equal("“може?”", new BufferedToken("“можі?”").ReplacementPlan("може", " ", ReplacementInterpretationReason.CustomRule).RenderedReplacement);
    }

    [Fact]
    public void Mutation_always_replays_rendered_replacement_and_boundary()
    {
        var plan = new BufferedToken("“можі?”").ReplacementPlan("може", "\n", ReplacementInterpretationReason.CustomRule);
        Assert.Equal("“може?”\n", plan.TextToType);
        Assert.Equal(Graphemes("“можі?”\n"), plan.CharacterCountToDelete);

        var emptyBoundary = new BufferedToken("можі,").ReplacementPlan("може", string.Empty, ReplacementInterpretationReason.CustomRule);
        Assert.Equal("може, ", emptyBoundary.TextToType);
    }

    [Fact]
    public void Layout_selection_consumes_punctuation_looking_keys_when_only_full_mapping_is_valid()
    {
        var semicolon = LayoutInterpretationPolicy.Select(new BufferedToken("nfrj;"), "також", "тако", fullIsValid: true, coreIsValid: false, boundary: " ");
        Assert.Equal("також", semicolon.ReplacementPlan?.RenderedReplacement);
        Assert.Equal(ReplacementInterpretationReason.LayoutFullToken, semicolon.ReplacementPlan?.InterpretationReason);
        Assert.False(semicolon.ReplacementPlan?.CanCreateCoreRule);

        var leadingComma = LayoutInterpretationPolicy.Select(new BufferedToken(",ed"), "був", "ув", fullIsValid: true, coreIsValid: false, boundary: " ");
        Assert.Equal("був", leadingComma.ReplacementPlan?.RenderedReplacement);
        Assert.False(leadingComma.ReplacementPlan?.CanCreateCoreRule);
    }

    [Fact]
    public void Layout_selection_preserves_punctuation_when_only_core_mapping_is_valid()
    {
        var decision = LayoutInterpretationPolicy.Select(new BufferedToken("ghbdsn,"), "привітб", "привіт", fullIsValid: false, coreIsValid: true, boundary: " ");
        Assert.Equal("привіт", decision.ReplacementPlan?.CorrectedCore);
        Assert.Equal(",", decision.ReplacementPlan?.PreservedTrailingPunctuation);
        Assert.Equal("привіт,", decision.ReplacementPlan?.RenderedReplacement);
        Assert.Equal(ReplacementInterpretationReason.LayoutCorePreservingEdges, decision.ReplacementPlan?.InterpretationReason);
        Assert.True(decision.ReplacementPlan?.CanCreateCoreRule);
    }

    [Fact]
    public void Layout_selection_is_suggestion_only_when_both_different_interpretations_are_valid()
    {
        var decision = LayoutInterpretationPolicy.Select(new BufferedToken("word,"), "повне", "ядро", fullIsValid: true, coreIsValid: true, boundary: " ");
        Assert.True(decision.IsSuggestionOnly);
        Assert.Null(decision.ReplacementPlan);
        Assert.Equal(["повне", "ядро,"], decision.Suggestions.Select(s => s.RenderedReplacement));
    }

    [Fact]
    public void Layout_selection_rejects_when_neither_interpretation_is_valid()
    {
        var decision = LayoutInterpretationPolicy.Select(new BufferedToken("word,"), "x", "y", fullIsValid: false, coreIsValid: false, boundary: " ");
        Assert.True(decision.IsRejected);
        Assert.Null(decision.ReplacementPlan);
    }

    [Fact]
    public void Custom_rule_matches_core_across_punctuation_variants()
    {
        var rule = new CustomAutoReplaceRule { Source = "можі", Target = "може" };
        Assert.True(rule.Matches("можі,"));
        Assert.True(rule.Matches(new BufferedToken("можі")));
        Assert.True(rule.Matches(new BufferedToken("можі,")));
        Assert.True(rule.Matches(new BufferedToken("“можі?”")));
    }

    [Fact]
    public void Full_token_rule_consumes_layout_key_that_looks_like_punctuation()
    {
        var rule = new CustomAutoReplaceRule { Source = "nfrj;", Target = "також", MatchesFullToken = true };
        Assert.True(rule.Matches("nfrj;"));
        Assert.False(rule.Matches("nfrj"));
        Assert.False(rule.Matches("nfrj;,"));
    }

    [Fact]
    public void Core_and_full_token_rules_have_distinct_match_scopes()
    {
        var core = new CustomAutoReplaceRule { Source = "nfrj", Target = "core" };
        var exact = new CustomAutoReplaceRule { Source = "nfrj;", Target = "також", MatchesFullToken = true };
        Assert.False(core.HasSameMatchScope(exact));
        Assert.True(exact.HasSameMatchScope(exact));
    }

    [Fact]
    public void Legacy_rule_without_match_scope_still_decodes_as_core_rule()
    {
        var encoded = CustomAutoReplaceRuleJson.Encode([new CustomAutoReplaceRule { Source = "можі", Target = "може" }]);
        ((System.Text.Json.Nodes.JsonObject)encoded[0]!).Remove("matchesFullToken");

        var rule = Assert.Single(CustomAutoReplaceRuleJson.Decode(encoded));
        Assert.Null(rule.MatchesFullToken);
        Assert.True(rule.Matches("можі,"));
    }

    [Fact]
    public void Allowlist_protects_bare_and_punctuated_variants_through_one_core_entry()
    {
        string[] allowlist = ["yoy"];
        Assert.True(AutoFixDecision.IsInAllowlist(new BufferedToken("yoy").Core, allowlist));
        Assert.True(AutoFixDecision.IsInAllowlist(new BufferedToken("yoy,").Core, allowlist));
        Assert.True(AutoFixDecision.IsInAllowlist(new BufferedToken("yoy?").Core, allowlist));
    }
}

// Port of: WordPlausibilityTests (Packages/PapugaKit/Tests/PapugaKitTests/WordPlausibilityTests.swift), 8 tests.
public sealed class WordPlausibilityTests
{
    [Fact]
    public void Accepts_ukrainian_apostrophe_forms()
    {
        foreach (var word in new[] { "п'ять", "м'ясо", "об'єкт", "сім'я", "здоров'я", "ім'я", "з'їзд", "комп'ютер" })
        {
            Assert.True(WordPlausibility.IsWordLike(word), word);
        }
    }

    [Fact]
    public void Accepts_typographic_and_modifier_apostrophes()
    {
        Assert.True(WordPlausibility.IsWordLike("п’ять"));
        Assert.True(WordPlausibility.IsWordLike("пʼять"));
    }

    [Fact]
    public void Accepts_hyphenated_compounds()
    {
        foreach (var word in new[] { "по-перше", "будь-який", "e-mail", "don't" })
        {
            Assert.True(WordPlausibility.IsWordLike(word), word);
        }
    }

    [Fact]
    public void Apostrophe_does_not_count_toward_the_consonant_run() => Assert.True(WordPlausibility.IsWordLike("здоров'я"));

    [Fact]
    public void Still_rejects_gibberish()
    {
        foreach (var word in new[] { "gktqhfqn", "dsl;tn", "htgjpbnjhs]", "bcdfg" })
        {
            Assert.False(WordPlausibility.IsWordLike(word), word);
        }
    }

    [Fact]
    public void Rejects_edge_and_doubled_connectors()
    {
        foreach (var word in new[] { "'ять", "ять'", "-word", "word-", "a--b", "can''t" })
        {
            Assert.False(WordPlausibility.IsWordLike(word), word);
        }
    }

    [Fact]
    public void Still_rejects_digits_and_symbols()
    {
        foreach (var word in new[] { "ab1", "a.b", "a_b", "a;b", "1234" })
        {
            Assert.False(WordPlausibility.IsWordLike(word), word);
        }
    }

    [Fact]
    public void Still_rejects_too_short_and_vowelless()
    {
        Assert.False(WordPlausibility.IsWordLike("a"));
        Assert.False(WordPlausibility.IsWordLike(string.Empty));
        Assert.False(WordPlausibility.IsWordLike("kg"));
    }
}
