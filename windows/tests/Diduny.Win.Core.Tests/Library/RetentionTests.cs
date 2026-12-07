using Diduny.Win.Core.Library;

namespace Diduny.Win.Core.Tests.Library;

// Port of: UsageStatsArchiveTests (DidunyTests/UsageStatsArchiveTests.swift), plus retention rules of spec 08 section 3.5.
// Adapted: test_unreadableArchiveThatCannotMoveIsNeverOverwritten uses an open file handle (Windows sharing) instead of
// POSIX folder permissions; it runs only on Windows.
public sealed class RetentionTests : LibraryTestBase
{
    public RetentionTests() => DictationRetention = HistoryRetentionPolicy.Days7;

    [Fact]
    public void PruningKeepsStatsAndReloadsThemAfterRestart()
    {
        var store = MakeStorage();
        SaveVoice(store, "one two three four", duration: 6);
        var before = new RecordingStatistics(store.UsageStatRows);

        store.PruneExpiredRecordings(Now.AddDays(30));
        Assert.Empty(store.Recordings);
        var after = new RecordingStatistics(store.UsageStatRows);
        Assert.Equal(1, after.RecordingCount);
        Assert.Equal(before.TranscribedWordCount, after.TranscribedWordCount);
        Assert.Equal(before.TotalDurationSeconds, after.TotalDurationSeconds);

        var reloaded = new RecordingStatistics(MakeStorage().UsageStatRows);
        Assert.Equal(1, reloaded.RecordingCount);
        Assert.Equal(4, reloaded.TranscribedWordCount);
    }

    [Fact]
    public void PruningAgainDoesNotDoubleCount()
    {
        var store = MakeStorage();
        SaveVoice(store);
        store.PruneExpiredRecordings(Now.AddDays(30));
        store.PruneExpiredRecordings(Now.AddDays(30));
        Assert.Single(store.UsageStatRows);
    }

    [Fact]
    public void ManualDeleteRemovesTheRecordingButKeepsItsStats()
    {
        var store = MakeStorage();
        var id = SaveVoice(store, "hi there");
        Assert.True(store.DeleteRecordings([id]));
        Assert.Empty(store.Recordings);
        Assert.Single(store.UsageStatRows);
        Assert.Equal(2, new RecordingStatistics(store.UsageStatRows).TranscribedWordCount);
    }

    [Fact]
    public void NeverRetentionSavesNoRecordingButCountsItsStats()
    {
        DictationRetention = HistoryRetentionPolicy.Never;
        var store = MakeStorage();
        Assert.Null(store.SaveRecording([1], new NewRecording { Type = RecordingType.Voice, DurationSeconds = 3, TranscriptionText = "five words are said here" }));
        Assert.Empty(store.Recordings);
        Assert.Empty(Directory.GetFiles(Paths.RecordingsDirectory));
        Assert.Equal(5, new RecordingStatistics(store.UsageStatRows).TranscribedWordCount);
        Assert.Equal(1, new RecordingStatistics(MakeStorage().UsageStatRows).RecordingCount);
    }

    [Fact]
    public void UnreadableArchiveIsMovedAsideNotOverwritten()
    {
        File.WriteAllText(Paths.UsageStatsArchiveFile, "not json");
        var store = MakeStorage();
        Assert.Empty(store.UsageStatRows);
        Assert.Contains(Directory.GetFiles(Root), f => Path.GetFileName(f).StartsWith("usage_stats_archive.unreadable-", StringComparison.Ordinal));
    }

    [Fact]
    public void FailedArchiveWriteKeepsTheRecording()
    {
        var store = MakeStorage(Options(archiveWriter: (_, _) => false));
        var id = SaveVoice(store);
        Assert.False(store.DeleteRecordings([id]));
        Assert.Equal([id], store.Recordings.Select(r => r.Id));
        store.PruneExpiredRecordings(Now.AddDays(30));
        Assert.Equal([id], store.Recordings.Select(r => r.Id));
        Assert.True(File.Exists(store.AudioFilePath(store.Recordings[0])));
    }

    [Fact]
    public void UnreadableArchiveThatCannotMoveIsNeverOverwritten()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        File.WriteAllText(Paths.UsageStatsArchiveFile, "not json");
        RecordingsLibraryStorage store;
        using (new FileStream(Paths.UsageStatsArchiveFile, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            store = MakeStorage();
        }

        var id = SaveVoice(store);
        Assert.False(store.DeleteRecordings([id]));
        Assert.Equal("not json", File.ReadAllText(Paths.UsageStatsArchiveFile));
    }

    [Fact]
    public void RefusedDeleteThenLaterDeleteKeepsCurrentNumbers()
    {
        var store = MakeStorage();
        var id = SaveVoice(store, "one");
        store.UpdateRecording(id, ProcessingStatus.Recording);
        Assert.False(store.DeleteRecordings([id])); // in-progress capture: refused, row archived early

        store.UpdateRecording(id, ProcessingStatus.Transcribed, "one two three");
        Assert.True(store.DeleteRecordings([id]));
        Assert.Equal(3, new RecordingStatistics(store.UsageStatRows).TranscribedWordCount);
    }

    [Fact]
    public void Retention_never_removes_live_or_recovery_rows_and_uses_the_meeting_policy_for_meetings()
    {
        MeetingRetention = HistoryRetentionPolicy.Days30;
        var store = MakeStorage();
        var oldVoice = SaveVoice(store, createdAt: Now.AddDays(-8));
        var freshVoice = SaveVoice(store, createdAt: Now.AddDays(-6));
        var oldMeeting = store.SaveRecording([1], new NewRecording { Type = RecordingType.Meeting, DurationSeconds = 1, CreatedAt = Now.AddDays(-8) }, forceSave: true)!.Value;
        var live = Guid.NewGuid();
        var recovery = Guid.NewGuid();
        store.BeginMeetingRecording(live, RecordingType.Meeting, Now.AddYears(-2));
        store.BeginMeetingRecording(recovery, RecordingType.Meeting, Now.AddYears(-2));
        store.MarkNeedsRecovery(recovery);

        store.PruneExpiredRecordings(Now);

        Assert.Equal(new[] { freshVoice, oldMeeting, live, recovery }.Order(), store.Recordings.Select(r => r.Id).Order());
        Assert.Contains(store.ArchivedUsageStats, r => r.Id == oldVoice);
    }

    [Fact]
    public void Expired_rows_are_pruned_on_load()
    {
        var id = Guid.NewGuid();
        AudioFile("old.wav");
        WriteMetadata([Row(id, ProcessingStatus.Transcribed, "old.wav", RecordingType.Voice) with { CreatedAt = Now.AddDays(-10) }]);

        var store = MakeStorage();

        Assert.Empty(store.Recordings);
        Assert.Single(store.UsageStatRows);
        Assert.False(File.Exists(Path.Combine(Paths.RecordingsDirectory, "old.wav")));
    }

    [Fact]
    public void Never_policy_cutoff_is_now_and_forever_has_none()
    {
        Assert.Equal(Now, HistoryRetentionPolicy.Never.ExpirationCutoff(Now, TimeZoneInfo.Utc));
        Assert.Null(HistoryRetentionPolicy.Forever.ExpirationCutoff(Now, TimeZoneInfo.Utc));
        Assert.Equal(Now.AddDays(-90), HistoryRetentionPolicy.Days90.ExpirationCutoff(Now, TimeZoneInfo.Utc));
        Assert.Equal(Now.AddYears(-1), HistoryRetentionPolicy.Year1.ExpirationCutoff(Now, TimeZoneInfo.Utc));
        Assert.Equal(HistoryRetentionPolicy.Forever, HistoryRetentionPolicyExtensions.ParseRawValue("unknown"));
        Assert.Equal(HistoryRetentionPolicy.Days7, HistoryRetentionPolicyExtensions.ParseRawValue("days7"));
    }
}
