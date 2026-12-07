using Diduny.Win.Core.Typing.Papuga;

namespace Diduny.Win.Core.Tests.Typing.Papuga;

// Port of: ProtectedLexiconTests (Packages/PapugaKit/Tests/PapugaKitTests/ProtectedLexiconTests.swift), 6 tests.
public sealed class ProtectedLexiconTests
{
    [Fact]
    public void Matcher_protects_known_brand_source()
    {
        var match = ProtectedLexiconStore.Shared.Match("payoneer");
        Assert.Equal("brand.payoneer", match?.Entry.Id);
        Assert.Equal("Payoneer", match?.Entry.Canonical);
        Assert.True(match?.ProtectsSource == true);
        Assert.True(match?.BoostsCandidate == true);
    }

    [Fact]
    public void Matcher_matches_domain_label()
    {
        var match = ProtectedLexiconStore.Shared.Match("github.com");
        var subdomainMatch = ProtectedLexiconStore.Shared.Match("docs.github.com");
        Assert.Equal("brand.github", match?.Entry.Id);
        Assert.Equal(ProtectedLexiconMatchMode.Exact, match?.Mode);
        Assert.Equal("brand.github", subdomainMatch?.Entry.Id);
        Assert.Equal(ProtectedLexiconMatchMode.DomainLabel, subdomainMatch?.Mode);
        Assert.True(ProtectedLexiconMatcher.IsDomainLike("docs.github.com"));
    }

    [Fact]
    public void Matcher_keeps_acronyms_case_sensitive()
    {
        Assert.Equal("acronym.api", ProtectedLexiconStore.Shared.Match("API")?.Entry.Id);
        Assert.Null(ProtectedLexiconStore.Shared.Match("api"));
    }

    [Fact]
    public void Prediction_scorer_boosts_protected_candidate()
    {
        var adjustment = ProtectedLexiconPredictionScorer.Adjustment("зфнщтуук", "payoneer", scoreCandidate: 0.35, threshold: 0.3);
        Assert.True(adjustment.HasCandidateBoost);
        Assert.True(adjustment.AdjustedCandidateScore > 0.35);
        Assert.Equal(0.12, adjustment.AdjustedThreshold, 3);
        Assert.False(adjustment.ShouldSuppress);
    }

    [Fact]
    public void Prediction_scorer_suppresses_protected_source()
    {
        var adjustment = ProtectedLexiconPredictionScorer.Adjustment("Payoneer", "Зфнщтуук", scoreCandidate: 0.95, threshold: 0.3);
        Assert.True(adjustment.ShouldSuppress);
        Assert.Equal("brand.payoneer", adjustment.OriginalMatch?.Entry.Id);
    }

    [Fact]
    public void Grammar_prompt_hints_extract_known_terms()
    {
        var hints = ProtectedLexiconPredictionScorer.GrammarPromptHints("Підготуй інструкцію для Payoneer, GitHub і SwiftUI.");
        Assert.Contains("Payoneer", hints);
        Assert.Contains("GitHub", hints);
        Assert.Contains("SwiftUI", hints);
    }

    /// <summary>Windows: the bundled pack is embedded and read (not the built-in fallback).</summary>
    [Fact]
    public void Bundled_pack_is_embedded_and_decodes()
    {
        using var stream = typeof(ProtectedLexiconStore).Assembly.GetManifestResourceStream("Diduny.papuga.ProtectedLexicon.protected-lexicon-core.json");
        Assert.NotNull(stream);
        using var reader = new StreamReader(stream);
        var pack = ProtectedLexiconPack.Decode(reader.ReadToEnd());
        Assert.NotNull(pack);
        Assert.Equal("global-core", pack.PackId);
        Assert.Equal(pack.Entries.Count, ProtectedLexiconStore.Shared.AllEntries.Count);
    }
}

// Port of: AutoFixMixedLanguagePolicyTests (Packages/PapugaKit/Tests/PapugaKitTests/AutoFixMixedLanguagePolicyTests.swift), 6 tests.
public sealed class AutoFixMixedLanguagePolicyTests
{
    [Fact]
    public void Classifier_skips_common_acronyms()
    {
        Assert.Equal(AutoFixTokenKind.Acronym, AutoFixTokenClassifier.Classify("API"));
        Assert.Equal(AutoFixTokenKind.Acronym, AutoFixTokenClassifier.Classify("QA"));
        Assert.Equal(AutoFixTokenKind.Acronym, AutoFixTokenClassifier.Classify("REST"));
        Assert.Equal(AutoFixTokenKind.Acronym, AutoFixTokenClassifier.Classify("JSON"));
    }

    [Fact]
    public void Classifier_skips_product_terms()
    {
        Assert.Equal(AutoFixTokenKind.ProductTerm, AutoFixTokenClassifier.Classify("iOS"));
        Assert.Equal(AutoFixTokenKind.ProductTerm, AutoFixTokenClassifier.Classify("macOS"));
        Assert.Equal(AutoFixTokenKind.ProductTerm, AutoFixTokenClassifier.Classify("SwiftUI"));
        Assert.Equal(AutoFixTokenKind.ProductTerm, AutoFixTokenClassifier.Classify("GitHub"));
    }

    [Fact]
    public void Classifier_skips_code_like_tokens()
    {
        Assert.Equal(AutoFixTokenKind.CodeLike, AutoFixTokenClassifier.Classify("xcodebuild"));
        Assert.Equal(AutoFixTokenKind.CodeLike, AutoFixTokenClassifier.Classify("localhost"));
        Assert.Equal(AutoFixTokenKind.CodeLike, AutoFixTokenClassifier.Classify("src/App.swift"));
        Assert.Equal(AutoFixTokenKind.Identifier, AutoFixTokenClassifier.Classify("my_variable"));
        Assert.Equal(AutoFixTokenKind.Identifier, AutoFixTokenClassifier.Classify("my-token"));
    }

    [Fact]
    public void Policy_skips_latin_intentional_terms()
    {
        var decision = AutoFixMixedLanguagePolicy.Decision("API", "ФЗШ", "en", "uk", scoreOriginal: 0.1, scoreCandidate: 0.9, threshold: 0.3);
        Assert.Equal(new MixedLanguageDecision.SkipAsIntentional(AutoFixTokenKind.Acronym), decision);
    }

    [Fact]
    public void Policy_does_not_skip_wrong_layout_cyrillic_for_english()
    {
        var decision = AutoFixMixedLanguagePolicy.Decision("црут", "when", "uk", "en", scoreOriginal: 0.1, scoreCandidate: 0.8, threshold: 0.3);
        Assert.Equal(MixedLanguageDecision.AutoReplace, decision);
    }

    [Fact]
    public void Policy_proposes_ambiguous_margin()
    {
        var decision = AutoFixMixedLanguagePolicy.Decision("ghbdtn", "привіт", "en", "uk", scoreOriginal: 0.2, scoreCandidate: 0.35, threshold: 0.3);
        Assert.Equal(MixedLanguageDecision.Propose, decision);
    }
}
