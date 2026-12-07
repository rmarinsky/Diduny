using Diduny.Win.Core.Library;
using Diduny.Win.Core.Presentation;

namespace Diduny.Win.Core.Tests.Presentation;

/// <summary>The detail pane rules (spec 05 section 3.8): RecordingDetailView, RecordingResultView, AudioPlaybackControlView.</summary>
public sealed class RecordingDetailRulesTests
{
    private static readonly DateTimeOffset Start = new(2026, 11, 6, 10, 0, 0, TimeSpan.Zero);

    private static RecordingRowItem Item(RecordingRowStatus status, string? text = null, double duration = 83) =>
        new(Guid.NewGuid(), Start, null, RecordingRowKind.Meeting, status, duration, TranscriptText: text);

    [Theory]
    [InlineData(RecordingRowStatus.NeedsRecovery, "text", RecordingDetailBody.Recovery)]
    [InlineData(RecordingRowStatus.Recording, null, RecordingDetailBody.InProgress)]
    [InlineData(RecordingRowStatus.Processing, "old", RecordingDetailBody.Processing)]
    [InlineData(RecordingRowStatus.Failed, "old", RecordingDetailBody.Failed)]
    [InlineData(RecordingRowStatus.Unprocessed, null, RecordingDetailBody.NoTranscript)]
    [InlineData(RecordingRowStatus.Transcribed, "", RecordingDetailBody.NoTranscript)]
    [InlineData(RecordingRowStatus.Transcribed, "hello", RecordingDetailBody.Transcript)]
    [InlineData(RecordingRowStatus.Translated, "привіт", RecordingDetailBody.Transcript)]
    [InlineData(RecordingRowStatus.PartiallyRecovered, "hello", RecordingDetailBody.Transcript)]
    public void Body_follows_the_status(RecordingRowStatus status, string? text, RecordingDetailBody expected) =>
        Assert.Equal(expected, RecordingDetailRules.Body(Item(status, text)));

    [Fact]
    public void Player_needs_final_playable_audio()
    {
        Assert.True(RecordingDetailRules.CanPlay(Item(RecordingRowStatus.Transcribed)));
        Assert.False(RecordingDetailRules.CanPlay(Item(RecordingRowStatus.Transcribed) with { HasPlayableAudio = false }));
        Assert.False(RecordingDetailRules.CanPlay(Item(RecordingRowStatus.NeedsRecovery)));
        Assert.False(RecordingDetailRules.CanPlay(Item(RecordingRowStatus.Recording)));
    }

    [Fact]
    public void Lines_are_sorted_with_timestamps_and_speakers()
    {
        var lines = RecordingDetailRules.Lines(
        [
            new TimedTranscriptSegment { StartMilliseconds = 65_000, Speaker = "2", Text = "Second." },
            new TimedTranscriptSegment { StartMilliseconds = 0, Speaker = "1", Text = "First." },
            new TimedTranscriptSegment { StartMilliseconds = 3_725_000, Speaker = "Speaker A", Text = "Late." },
            new TimedTranscriptSegment { StartMilliseconds = 70_000, Text = "No speaker." },
            new TimedTranscriptSegment { StartMilliseconds = 80_000, Speaker = "1", Text = "  " },
        ]);

        Assert.Equal(4, lines.Count);
        Assert.Equal(new TranscriptLine(0, "00:00", "1", null, "First."), lines[0]);
        Assert.Equal(new TranscriptLine(65, "01:05", "2", null, "Second."), lines[1]);
        Assert.Equal(new TranscriptLine(70, "01:10", null, null, "No speaker."), lines[2]);
        Assert.Equal(new TranscriptLine(3725, "1:02:05", null, "Speaker A", "Late."), lines[3]);
    }

    [Fact]
    public void Me_and_others_show_as_stored_not_as_speaker_me()
    {
        var lines = RecordingDetailRules.Lines(
        [
            new TimedTranscriptSegment { StartMilliseconds = 0, Speaker = "Me", Text = "Hi." },
            new TimedTranscriptSegment { StartMilliseconds = 5_000, Speaker = "Інші", Text = "Привіт." },
        ]);

        Assert.Equal(new TranscriptLine(0, "00:00", null, "Me", "Hi."), lines[0]);
        Assert.Equal(new TranscriptLine(5, "00:05", null, "Інші", "Привіт."), lines[1]);
    }

    [Fact]
    public void Lines_are_empty_without_segments() => Assert.Empty(RecordingDetailRules.Lines(null));

    [Theory]
    [InlineData("Speaker 3", "3")]
    [InlineData("speaker 12", "12")]
    [InlineData("Speaker A", null)]
    [InlineData("speaker_1", null)]
    [InlineData(null, null)]
    public void Speaker_number(string? label, string? expected) => Assert.Equal(expected, RecordingDetailRules.SpeakerNumber(label));

    [Fact]
    public void Chapters_are_sorted_and_numbered()
    {
        var chapters = RecordingDetailRules.Chapters(
        [
            new MeetingChapter { Id = Guid.NewGuid(), TimestampSeconds = 600.4, Label = "Chapter 2", CreatedAt = Start },
            new MeetingChapter { Id = Guid.NewGuid(), TimestampSeconds = 75, Label = "Chapter 1", CreatedAt = Start },
            new MeetingChapter { Id = Guid.NewGuid(), TimestampSeconds = -3, Label = "Budget", CreatedAt = Start },
        ]);

        Assert.Equal([0, 75, 600.4], chapters.Select(c => c.Seconds));
        Assert.Equal(["00:00", "01:15", "10:00"], chapters.Select(c => c.Timestamp));
        Assert.Equal([null, 1, 2], chapters.Select(c => c.Number));
        Assert.Equal("Budget", chapters[0].Label);
    }

    [Theory]
    [InlineData("Chapter 7", 7)]
    [InlineData("Chapter x", null)]
    [InlineData("chapter 1", null)]
    [InlineData("Intro", null)]
    public void Chapter_number(string label, int? expected) => Assert.Equal(expected, RecordingDetailRules.ChapterNumber(label));

    [Fact]
    public void Duration_is_minutes_and_seconds_without_hours()
    {
        Assert.Equal("1:23", RecordingDetailRules.DurationText(Item(RecordingRowStatus.Transcribed, duration: 83.9)));
        Assert.Equal("64:02", RecordingDetailRules.DurationText(Item(RecordingRowStatus.Transcribed, duration: 3842)));
        Assert.Equal("2:00", RecordingDetailRules.DurationText(Item(RecordingRowStatus.Recording, duration: 0) with { EndedAt = Start.AddMinutes(2) }));
        Assert.Equal("0:00", RecordingDetailRules.DurationText(Item(RecordingRowStatus.Recording, duration: 0)));
    }

    [Fact]
    public void Position_text_and_effective_duration()
    {
        Assert.Equal("0:00 / 1:23", RecordingDetailRules.PositionText(0, 83.5));
        Assert.Equal("61:01 / 64:02", RecordingDetailRules.PositionText(3661, 3842));
        Assert.Equal("0:00 / 0:00", RecordingDetailRules.PositionText(double.NaN, -1));
        Assert.Equal(12, RecordingDetailRules.EffectiveDuration(12, 99));
        Assert.Equal(99, RecordingDetailRules.EffectiveDuration(0, 99));
        Assert.Equal(0.01, RecordingDetailRules.EffectiveDuration(0, 0));
    }

    [Theory]
    [InlineData(1000, 400)]
    [InlineData(1279, 400)]
    [InlineData(1280, 480)]
    [InlineData(1700, 560)]
    [InlineData(2000, 560)]
    [InlineData(2100, 613)]
    public void Inspector_width(double window, double expected) => Assert.Equal(expected, RecordingDetailRules.InspectorWidth(window));

    // P9 (spec 14 section 9): the description field falls back to the YouTube description.
    [Fact]
    public void Description_field_uses_the_youtube_description_when_the_row_has_none()
    {
        var youtube = new RemoteMediaSourceMetadata
        {
            Provider = RemoteMediaSourceMetadata.YouTubeProvider,
            MediaId = "abcdefghijk",
            CanonicalUrl = "https://www.youtube.com/watch?v=abcdefghijk",
            Title = "Talk",
            Description = "From the channel",
        };
        var row = new Recording
        {
            Id = Guid.NewGuid(),
            CreatedAt = Start,
            Type = RecordingType.FileTranscription,
            AudioFileName = "a.flac",
            DurationSeconds = 60,
            FileSizeBytes = 1,
            Status = ProcessingStatus.Transcribed,
            RemoteSource = youtube,
        };

        Assert.Equal("From the channel", RecordingDetailRules.DescriptionFieldText(row));
        Assert.Equal("Mine", RecordingDetailRules.DescriptionFieldText(row with { Description = "Mine" }));
        Assert.Equal(string.Empty, RecordingDetailRules.DescriptionFieldText(row with { Description = string.Empty }));
        Assert.Equal(string.Empty, RecordingDetailRules.DescriptionFieldText(row with { RemoteSource = null }));
    }
}
