using Diduny.Win.Core.Presentation;

namespace Diduny.Win.Core.Tests.Presentation;

/// <summary>Port of the row rules of RecordingRowView (spec 05 sections 3.3 and 3.4).</summary>
public sealed class RecordingRowRulesTests
{
    private static RecordingRowItem Item(RecordingRowStatus status, string? text = null) =>
        new(Guid.NewGuid(), new DateTimeOffset(2026, 11, 6, 10, 0, 0, TimeSpan.Zero), null, RecordingRowKind.Voice, status, 83, TranscriptText: text);

    [Theory]
    [InlineData(RecordingRowStatus.Processing)]
    [InlineData(RecordingRowStatus.Recording)]
    [InlineData(RecordingRowStatus.NeedsRecovery)]
    public void Primary_action_is_hidden_while_work_runs(RecordingRowStatus status) =>
        Assert.Equal(RecordingPrimaryAction.Hidden, RecordingRowRules.PrimaryAction(Item(status, "text")));

    [Fact]
    public void Primary_action_is_copy_with_text_else_transcribe()
    {
        Assert.Equal(RecordingPrimaryAction.Copy, RecordingRowRules.PrimaryAction(Item(RecordingRowStatus.Transcribed, "hello")));
        Assert.Equal(RecordingPrimaryAction.Copy, RecordingRowRules.PrimaryAction(Item(RecordingRowStatus.Failed, "old text")));
        Assert.Equal(RecordingPrimaryAction.Transcribe, RecordingRowRules.PrimaryAction(Item(RecordingRowStatus.Unprocessed)));
        Assert.Equal(RecordingPrimaryAction.Transcribe, RecordingRowRules.PrimaryAction(Item(RecordingRowStatus.Failed, string.Empty)));
    }

    [Theory]
    [InlineData(0, "0:00")]
    [InlineData(83.9, "1:23")]
    [InlineData(3599, "59:59")]
    [InlineData(3600, "1:00:00")]
    [InlineData(3723, "1:02:03")]
    [InlineData(-5, "0:00")]
    public void Duration_text(double seconds, string expected) => Assert.Equal(expected, RecordingRowRules.DurationText(seconds));

    [Fact]
    public void Day_kind_today_yesterday_weekday_date()
    {
        var now = new DateTime(2026, 11, 6, 10, 0, 0);
        Assert.Equal(RecordingDayKind.Today, RecordingRowRules.DayKind(new DateTime(2026, 11, 6, 0, 1, 0), now));
        Assert.Equal(RecordingDayKind.Yesterday, RecordingRowRules.DayKind(new DateTime(2026, 11, 5, 23, 59, 0), now));
        Assert.Equal(RecordingDayKind.Weekday, RecordingRowRules.DayKind(new DateTime(2026, 11, 1, 9, 0, 0), now));
        Assert.Equal(RecordingDayKind.Date, RecordingRowRules.DayKind(new DateTime(2026, 10, 30, 9, 0, 0), now));
    }

    [Fact]
    public void Time_range_uses_the_end_or_an_ellipsis_while_recording()
    {
        var item = Item(RecordingRowStatus.Transcribed) with { EndedAt = new DateTimeOffset(2026, 11, 6, 10, 5, 0, TimeSpan.Zero) };
        Assert.Equal("10:00–10:05", RecordingRowRules.TimeRange(item, TimeZoneInfo.Utc));
        Assert.Equal("10:00–…", RecordingRowRules.TimeRange(item with { Status = RecordingRowStatus.Recording }, TimeZoneInfo.Utc));
        Assert.Equal("10:00", RecordingRowRules.TimeRange(item with { EndedAt = null, DurationSeconds = 0 }, TimeZoneInfo.Utc));
    }

    [Fact]
    public void Preview_is_red_for_failures_and_failed_recovery_only()
    {
        Assert.True(RecordingRowRules.PreviewIsError(Item(RecordingRowStatus.Failed)));
        Assert.False(RecordingRowRules.PreviewIsError(Item(RecordingRowStatus.NeedsRecovery)));
        Assert.True(RecordingRowRules.PreviewIsError(Item(RecordingRowStatus.NeedsRecovery) with { StatusDetail = "x" }));
        Assert.False(RecordingRowRules.CanDelete(Item(RecordingRowStatus.Recording)));
        Assert.True(RecordingRowRules.CanDelete(Item(RecordingRowStatus.NeedsRecovery)));
    }

    [Theory]
    [InlineData("a@b.co", true)]
    [InlineData("tester@example.com", true)]
    [InlineData("a@b", false)]
    [InlineData("@b.co", false)]
    [InlineData("a@@b.co", false)]
    [InlineData("a b@c.co", false)]
    [InlineData("a@b..co", false)]
    [InlineData("", false)]
    public void Email_validation_matches_the_Mac(string email, bool valid) => Assert.Equal(valid, SignInInput.IsValidEmail(email));

    [Fact]
    public void Code_keeps_six_ascii_digits()
    {
        Assert.Equal("123456", SignInInput.NormalizeCode(" 123-456 7"));
        Assert.Equal("12", SignInInput.NormalizeCode("1٣2"));
        Assert.True(SignInInput.IsCompleteCode("000000"));
        Assert.False(SignInInput.IsCompleteCode("12345"));
    }
}
