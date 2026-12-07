using Diduny.Win.Core.Library;
using Diduny.Win.Core.Library.Versions;

namespace Diduny.Win.Core.Tests.Library.Trim;

// Version ordering tests written from RecordingVersions (Diduny/Features/RecordingsLibrary/RecordingResultView.swift),
// spec 12 section 9.2: the Mac has no unit test for it.
public sealed class RecordingVersionsTests : LibraryTestBase
{
    private static TranscriptVersion V(string text, int minute, TranscriptVersion.VersionKind kind = TranscriptVersion.VersionKind.Cloud, string? target = null) => new()
    {
        Id = Guid.NewGuid(),
        CreatedAt = Now.AddMinutes(minute),
        Kind = kind,
        Text = text,
        TargetLanguageCode = target,
    };

    private static Recording WithHistory(params TranscriptVersion[] history) =>
        Row(Guid.NewGuid(), ProcessingStatus.Transcribed, "a.flac") with { TranscriptHistory = history, TranscriptionText = history[^1].Text };

    [Fact]
    public void CurrentIsTheNewestOriginalAndTranslationsAreNotOriginals()
    {
        var versions = new RecordingVersions(WithHistory(
            V("first", 1),
            V("second", 2, TranscriptVersion.VersionKind.Local),
            V("english", 3, TranscriptVersion.VersionKind.Translation, "en")));
        Assert.Equal("second", versions.Current!.Text);
        Assert.Equal(["second", "first"], versions.Originals.Select(v => v.Text));
        Assert.Equal(1, versions.PreviousCount);
        Assert.Equal(["english"], versions.Translations.Select(v => v.Text));
    }

    [Fact]
    public void OnlyTheNewestTranslationPerLanguageInFirstCreationOrder()
    {
        var versions = new RecordingVersions(WithHistory(
            V("orig", 0),
            V("en old", 1, TranscriptVersion.VersionKind.Translation, "en"),
            V("de", 2, TranscriptVersion.VersionKind.Translation, "de"),
            V("en new", 3, TranscriptVersion.VersionKind.Translation, "en")));

        // Newest per language: "en new" (minute 3) and "de" (minute 2), ordered by creation of the kept versions.
        Assert.Equal(["de", "en new"], versions.Translations.Select(v => v.Text));
        Assert.True(versions.HasTranslation("en"));
        Assert.False(versions.HasTranslation("uk"));
    }

    [Fact]
    public void ShownFollowsTabThenPickedVersionThenCurrent()
    {
        var first = V("first", 1);
        var versions = new RecordingVersions(WithHistory(first, V("second", 2), V("english", 3, TranscriptVersion.VersionKind.Translation, "en")));
        Assert.Equal("second", versions.Shown(null, null)!.Text);
        Assert.Equal("first", versions.Shown(null, first.Id)!.Text);
        Assert.Equal("english", versions.Shown("en", first.Id)!.Text);
        Assert.Equal("second", versions.Shown("fr", Guid.NewGuid())!.Text);
    }

    [Fact]
    public void LegacyScalarTranscriptIsTheOneCurrentVersion()
    {
        var legacy = Row(Guid.NewGuid(), ProcessingStatus.Transcribed, "a.flac") with { TranscriptionText = "old text" };
        var versions = new RecordingVersions(legacy);
        Assert.Equal("old text", versions.Current!.Text);
        Assert.Equal(0, versions.PreviousCount);
        Assert.Empty(new RecordingVersions(Row(Guid.NewGuid(), ProcessingStatus.Unprocessed)).Originals);
    }

    [Fact]
    public void TranscribeTwiceGivesOnePreviousVersion()
    {
        var store = MakeStorage();
        var id = SaveVoice(store, "one");
        Clock.UtcNow = Now.AddMinutes(5);
        Assert.True(store.CompleteTranscription(id, ProcessingStatus.Transcribed, "two", null, TranscriptVersion.VersionKind.Cloud));
        var versions = new RecordingVersions(store.Recordings.Single());
        Assert.Equal(1, versions.PreviousCount);
        Assert.Equal("two", versions.Current!.Text);
        Assert.Equal("one", versions.Originals[1].Text);
    }

    [Fact]
    public void CopyCleansDictationTextAndKeepsMeetingTextRaw()
    {
        Assert.Equal("hi", RecordingCopyText.Prepare("  hi \n", RecordingType.Voice));
        Assert.Equal("hi", RecordingCopyText.Prepare("hi\n", RecordingType.FileTranscription));
        Assert.Equal("  hi \n", RecordingCopyText.Prepare("  hi \n", RecordingType.Meeting));
    }
}
