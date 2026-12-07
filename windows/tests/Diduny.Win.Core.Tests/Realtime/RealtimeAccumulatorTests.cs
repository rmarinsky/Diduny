using Diduny.Win.Core.Realtime;

namespace Diduny.Win.Core.Tests.Realtime;

// Port of: VoiceTranslationTests (DidunyTests/VoiceTranslationTests.swift), the RealtimeTranslationAccumulator tests.
// Skipped: test_voiceFeedbackShowsOneOutputDirection (AppDelegate UI), test_outputPlan* (DictationOutput, not in
// this port). RealtimeVoiceAccumulator has no Swift tests; the dictation session contract test covers it, plus the
// snapshot test below.
public sealed class RealtimeAccumulatorTests
{
    [Fact]
    public void MixedSpeechPreservesTargetLanguageWordsInOrder()
    {
        var accumulator = new RealtimeTranslationAccumulator("en");
        accumulator.Process(
        [
            new("Ready. ", true, language: "en", translationStatus: "none"),
            new("Я обираю режим ", true, language: "uk", translationStatus: "original"),
            new("I choose ", true, language: "en", sourceLanguage: "uk", translationStatus: "translation"),
            new("translate.", true, language: "en", translationStatus: "none"),
        ]);

        Assert.Equal("Ready. I choose translate.", accumulator.BestText(includeProvisional: false));
    }

    [Fact]
    public void OutputDoesNotFallBackToAnotherLanguage()
    {
        var accumulator = new RealtimeTranslationAccumulator("en");
        accumulator.Process(
        [
            new("Я обираю режим", true, language: "uk", translationStatus: "original"),
            new(" перекладу", true, language: "uk", translationStatus: "translation"),
            new(" тест", true, language: "uk", translationStatus: "none"),
        ]);

        Assert.Equal(string.Empty, accumulator.BestText());
    }

    [Fact]
    public void TargetLanguageSpeechDoesNotRequireOptionalLanguageMetadata()
    {
        var accumulator = new RealtimeTranslationAccumulator("en");
        accumulator.Process([new("Keep the issue open.", true, translationStatus: "none")]);

        Assert.Equal("Keep the issue open.", accumulator.BestText(includeProvisional: false));
    }

    [Fact]
    public void LatestProvisionalOutputReplacesThePreviousSnapshot()
    {
        var accumulator = new RealtimeTranslationAccumulator("en");
        accumulator.Process(
        [
            new("I choose ", true, language: "en", translationStatus: "translation"),
            new("transit", false, language: "en", translationStatus: "none"),
        ]);
        accumulator.Process([new("translate.", false, language: "en", translationStatus: "none")]);

        Assert.Equal("I choose translate.", accumulator.BestText());
        Assert.Equal("I choose", accumulator.BestText(includeProvisional: false));

        accumulator.Process([new("translate.", true, language: "en", translationStatus: "none")]);
        Assert.Equal("I choose translate.", accumulator.BestText());
    }

    [Fact]
    public void AccumulatorKeepsSpokenWordsForSwitchingBackToOriginal()
    {
        var accumulator = new RealtimeTranslationAccumulator("en");
        accumulator.Process(
        [
            new("Ready. ", true, language: "en", translationStatus: "none"),
            new("Я обираю ", true, language: "uk", translationStatus: "original"),
            new("I choose ", true, language: "en", translationStatus: "translation"),
            new("режим", false, language: "uk", translationStatus: "original"),
        ]);

        Assert.Equal("Ready. Я обираю режим", accumulator.OriginalText());
    }

    [Fact]
    public void AccumulatorSpokenWordsExcludeEveryTranslationStatusThePanelHides()
    {
        var accumulator = new RealtimeTranslationAccumulator("en");
        accumulator.Process(
        [
            new("Привіт", true, language: "uk", translationStatus: "original"),
            new(" Hello", true, language: "en", translationStatus: "translated"),
            new(" Hi", true, language: "en", translationStatus: "target"),
        ]);

        Assert.Equal("Привіт", accumulator.OriginalText());
    }

    [Fact]
    public void VoiceAccumulatorAppendsFinalsAndKeepsTheLatestProvisionalSnapshot()
    {
        var accumulator = new RealtimeVoiceAccumulator();
        accumulator.Process([new("Привіт", false)]);
        accumulator.Process([new("Привіт,", true), new(" це", false)]);

        Assert.Equal("Привіт, це", accumulator.BestText());
        Assert.Equal("Привіт,", accumulator.BestText(includeProvisional: false));

        accumulator.Process([new(" тест.", true)]);
        Assert.Equal("Привіт, тест.", accumulator.BestText());
    }

    [Fact]
    public void TranslationOutputStatuses()
    {
        Assert.True(new RealtimeToken("x", true, translationStatus: "Translation").IsTranslationOutput);
        Assert.True(new RealtimeToken("x", true, translationStatus: "translated").IsTranslationOutput);
        Assert.True(new RealtimeToken("x", true, translationStatus: "target").IsTranslationOutput);
        Assert.False(new RealtimeToken("x", true, translationStatus: "original").IsTranslationOutput);
        Assert.False(new RealtimeToken("x", true).IsTranslationOutput);
    }
}
