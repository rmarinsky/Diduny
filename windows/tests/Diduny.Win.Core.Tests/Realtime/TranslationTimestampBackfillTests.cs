using Diduny.Win.Core.Realtime;

namespace Diduny.Win.Core.Tests.Realtime;

// Port of: TranslationTimestampBackfillTests (DidunyTests/TranslationTimestampBackfillTests.swift)
// All 4 tests ported.
public sealed class TranslationTimestampBackfillTests
{
    [Fact]
    public void TranslationTokensInheritStartFromPrecedingOriginalsOfTheSameSpeaker()
    {
        var backfill = new TranslationTimestampBackfill();
        RealtimeToken[] tokens =
        [
            new("Hello", true, "1", 1200, 1400, translationStatus: "original"),
            new(" there", true, "1", 1400, 1600, translationStatus: "original"),
            new("Привіт", true, "1", 0, 0, "uk", "en", "translation"),
            new("Hi", true, "2", 5000, 5200, translationStatus: "original"),
            new("Привіт", true, "2", 0, 0, "uk", "en", "translation"),
        ];

        var annotated = backfill.Annotate(tokens);

        Assert.Equal(5, annotated.Count);
        Assert.Equal(1200, annotated[0].StartMs);
        Assert.Equal(1400, annotated[1].StartMs);
        Assert.Equal("Привіт", annotated[2].Text);
        Assert.Equal(1200, annotated[2].StartMs);
        Assert.Equal(1200, annotated[2].EndMs);
        Assert.Equal("1", annotated[2].Speaker);
        Assert.Equal(5000, annotated[3].StartMs);
        Assert.Equal(5000, annotated[4].StartMs);
        Assert.Equal("2", annotated[4].Speaker);
    }

    [Fact]
    public void TranslationWithoutAMatchingSpeakerFallsBackToTheLastGlobalStart()
    {
        var backfill = new TranslationTimestampBackfill();
        var annotated = backfill.Annotate(
        [
            new("Hello", true, "1", 3000, 3200, translationStatus: "original"),
            new("Привіт", true, null, 0, 0, translationStatus: "translation"),
        ]);

        Assert.Equal(3000, annotated[1].StartMs);
    }

    [Fact]
    public void ResetClearsTracking()
    {
        var backfill = new TranslationTimestampBackfill();
        backfill.Annotate([new("Hello", true, "1", 9000, 9100, translationStatus: "original")]);
        backfill.Reset();

        var annotated = backfill.Annotate([new("Привіт", true, "1", 0, 0, translationStatus: "translation")]);

        Assert.Equal(0, annotated[0].StartMs);
    }

    [Fact]
    public void NonTranslationTokensPassThroughUnchanged()
    {
        var backfill = new TranslationTimestampBackfill();
        var original = new RealtimeToken("Hello", true, "1", 400, 500, translationStatus: "original");

        Assert.Equal(original, backfill.Annotate([original])[0]);
    }
}
