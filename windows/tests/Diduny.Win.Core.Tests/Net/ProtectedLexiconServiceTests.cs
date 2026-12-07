using Diduny.Win.Core.Net;
using Diduny.Win.Core.Vocabulary;

namespace Diduny.Win.Core.Tests.Net;

// Port of: ProtectedLexiconServiceTests (DidunyTests/ProtectedLexiconServiceTests.swift)
// Skipped: PapugaKit ProtectedLexiconTests (the typing matcher and prediction scorer belong to the typing engine).
// Added: every multi-word alias, word boundaries, packs, and the cleanup step that runs it.
public sealed class ProtectedLexiconServiceTests
{
    private static readonly ProtectedLexiconMatcher BuiltIn = new(ProtectedLexiconService.BuiltInEntries);

    [Fact]
    public void Prompt_builder_appends_lexicon_hints_without_dropping_the_user_prompt()
    {
        var prompt = ProtectedLexiconPromptBuilder.MergedPrompt("Prefer short punctuation.", "en", lexicon: BuiltIn);

        Assert.NotNull(prompt);
        Assert.Contains("Prefer short punctuation.", prompt, StringComparison.Ordinal);
        Assert.Contains("Payoneer", prompt, StringComparison.Ordinal);
        Assert.Contains("GitHub", prompt, StringComparison.Ordinal);
    }

    [Fact]
    public void Postprocess_normalizes_high_confidence_aliases()
    {
        Assert.Equal(
            "Please open GitHub and check Payoneer account.",
            BuiltIn.PostprocessTranscript("Please open git hub and check pay one ear account."));
    }

    [Fact]
    public void Postprocess_preserves_unrelated_text()
    {
        const string text = "This transcript has no protected aliases.";
        Assert.Same(text, BuiltIn.PostprocessTranscript(text));
    }

    [Theory]
    [InlineData("open ai", "OpenAI")]
    [InlineData("Chat GPT", "ChatGPT")]
    [InlineData("swift ui", "SwiftUI")]
    [InlineData("app kit", "AppKit")]
    [InlineData("ui kit", "UIKit")]
    [InlineData("x code", "Xcode")]
    [InlineData("visual studio code", "VS Code")]
    [InlineData("way  for pay", "WayForPay")]
    [InlineData("liq pay", "LiqPay")]
    public void Every_multi_word_alias_gets_the_canonical_spelling(string alias, string canonical) =>
        Assert.Equal($"use {canonical} now", BuiltIn.PostprocessTranscript($"use {alias} now"));

    [Fact]
    public void Aliases_inside_other_words_and_single_words_stay()
    {
        Assert.Equal("legit hubris", BuiltIn.PostprocessTranscript("legit hubris"));
        Assert.Equal("figma cursor github", BuiltIn.PostprocessTranscript("figma cursor github"));
        Assert.Equal("відкрий GitHub.", BuiltIn.PostprocessTranscript("відкрий git hub."));
    }

    [Fact]
    public void A_pack_entry_replaces_the_built_in_one_with_the_same_id_and_adds_new_ones()
    {
        const string pack = """
            {"entries": [
              {"id": "brand.github", "canonical": "GitHub Inc", "aliases": ["git hub"], "actions": ["didunyPostprocess"], "languages": ["en"], "confidence": 0.9},
              {"id": "brand.monobank", "canonical": "monobank", "aliases": ["mono bank"], "actions": ["didunyVocabularyHint", "didunyPostprocess"], "languages": ["uk"], "confidence": 0.99}
            ]}
            """;
        var entries = ProtectedLexiconService.LoadEntries("packs", _ => [pack, "not json"]);
        var matcher = new ProtectedLexiconMatcher(entries);

        Assert.Equal(14, entries.Count);
        Assert.Equal("brand.github", entries[1].Id);
        Assert.Equal("GitHub Inc mono", matcher.PostprocessTranscript("git hub mono"));
        Assert.Equal("monobank", matcher.PostprocessTranscript("mono bank"));
        var hints = matcher.VocabularyHints("uk", 32);
        Assert.Equal("monobank", hints[0]);
        Assert.DoesNotContain("GitHub Inc", hints);
    }

    [Fact]
    public void Without_packs_the_built_in_entries_are_used()
    {
        Assert.Same(ProtectedLexiconService.BuiltInEntries, ProtectedLexiconService.LoadEntries("packs", _ => []));
        Assert.Equal(
            ["AppKit", "ChatGPT", "Cursor", "Figma", "GitHub", "LiqPay", "OpenAI", "Payoneer", "SwiftUI", "UIKit", "VS Code", "WayForPay", "Xcode"],
            BuiltIn.VocabularyHints(null, 300));
    }

    [Fact]
    public void The_cleanup_step_applies_the_lexicon()
    {
        Assert.Equal("push to GitHub", TranscriptCleanupService.LocalLexiconPostprocess("push to git hub"));
    }
}
