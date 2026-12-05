using System.Text.Json;
using Diduny.Win.Core.Library;

namespace Diduny.Win.Core.Tests.Library;

// Port of: the RecoveryState tests of InProgressRecordingStoreTests (DidunyTests/InProgressRecordingStoreTests.swift)
// and ProcessingReliabilityTests.journalKeepsTheCloudJobAndDropsFinishedItems (journal part only; the queue service is not ported).
// Skipped: the InProgressRecordingStore tests (P3), RecoveryRecordingProcessor and InterruptedWAVRecovery tests
// (need AVAudioFile; the audio repair belongs to the audio port).
public sealed class RecoveryStateAndQueueTests : LibraryTestBase
{
    [Fact]
    public void ManagedMeetingRecoveryStateIdentifiesInProgressSession()
    {
        var id = Guid.NewGuid();
        var state = new RecoveryState
        {
            TempFilePath = Path.Combine(Paths.InProgressRecordingsDirectory, id.ToString().ToUpperInvariant(), "chunk_001.wav"),
            StartTime = Now,
            RecordingType = RecoveryRecordingType.Meeting,
        };
        Assert.Equal(id, state.InProgressMeetingRecordingId);
    }

    [Fact]
    public void LegacyRecoveryStateIsNotManagedInProgressMeeting()
    {
        var state = new RecoveryState
        {
            TempFilePath = Path.Combine(Paths.RecoveryAudioDirectory, "recording.wav"),
            StartTime = Now,
            RecordingType = RecoveryRecordingType.Meeting,
        };
        Assert.Null(state.InProgressMeetingRecordingId);
    }

    [Fact]
    public void VoiceRecoveryRetainsOutputLanguageAndSourceHintsAcrossPersistence()
    {
        var manager = new RecoveryStateManager(Paths);
        var state = new RecoveryState
        {
            TempFilePath = manager.MakeRecordingPath(),
            StartTime = Now,
            RecordingType = RecoveryRecordingType.Translation,
            TranslationTargetLanguage = "fr",
            TranslationLanguageHints = ["en", "uk", "fr"],
        };
        Assert.True(manager.SaveState(state));

        var restored = manager.LoadState()!;
        Assert.Equal("fr", restored.TranslationTargetLanguage);
        Assert.Equal(["en", "uk", "fr"], restored.TranslationLanguageHints!);
        Assert.Equal(Now, restored.StartTime);
        Assert.Equal(RecoveryRecordingType.Translation, restored.RecordingType);
        Assert.Equal(RecordingType.Translation, restored.RecordingType.LibraryType());

        var json = JsonDocument.Parse(File.ReadAllText(Paths.RecoveryStateFile)).RootElement;
        Assert.Equal("2026-12-03T12:00:00Z", json.GetProperty("startTime").GetString());
        Assert.Equal("translation", json.GetProperty("recordingType").GetString());
    }

    [Fact]
    public void VoiceRecoveryDecodesLegacyStateWithoutOutputLanguage()
    {
        Directory.CreateDirectory(Root);
        File.WriteAllText(Paths.RecoveryStateFile, """{"tempFilePath":"C:\\recording.wav","startTime":0,"recordingType":"translation"}""");
        var state = new RecoveryStateManager(Paths).LoadState()!;
        Assert.Equal(RecoveryRecordingType.Translation, state.RecordingType);
        Assert.Equal(new DateTimeOffset(2001, 1, 1, 0, 0, 0, TimeSpan.Zero), state.StartTime);
        Assert.Null(state.TranslationTargetLanguage);
        Assert.Null(state.TranslationLanguageHints);
    }

    [Fact]
    public void Recording_path_is_in_RecoveryAudio_and_orphan_check_reports_the_file()
    {
        var manager = new RecoveryStateManager(Paths);
        var path = manager.MakeRecordingPath();
        Assert.Equal(Paths.RecoveryAudioDirectory, Path.GetDirectoryName(path));
        Assert.Matches("^diduny_[0-9A-F]{8}-[0-9A-F]{4}-[0-9A-F]{4}-[0-9A-F]{4}-[0-9A-F]{12}\\.wav$", Path.GetFileName(path));
        Assert.True(Directory.Exists(Paths.RecoveryAudioDirectory));

        Assert.Null(manager.HasOrphanedRecording());
        manager.SaveState(new RecoveryState { TempFilePath = path, StartTime = Now, RecordingType = RecoveryRecordingType.Voice });
        Assert.False(manager.HasOrphanedRecording()!.Value.FileExists);
        File.WriteAllText(path, "RIFF");
        Assert.True(manager.HasOrphanedRecording()!.Value.FileExists);

        manager.ClearState();
        Assert.Null(manager.LoadState());
        Assert.False(File.Exists(Paths.RecoveryStateFile));
    }

    [Fact]
    public void Unreadable_recovery_state_loads_as_none()
    {
        File.WriteAllText(Paths.RecoveryStateFile, "{");
        Assert.Null(new RecoveryStateManager(Paths).LoadState());
    }

    [Fact]
    public void JournalKeepsTheCloudJobAndRoundTrips()
    {
        var journal = new QueueJournal(Paths.ProcessingQueueFile);
        var id = Guid.NewGuid();
        journal.Save(
        [
            new QueueJournalEntry { RecordingId = id, Action = QueueJournalEntry.QueueAction.Transcribe, CloudJobId = "job-1" },
            new QueueJournalEntry
            {
                RecordingId = Guid.NewGuid(),
                Action = QueueJournalEntry.QueueAction.TranscribeDiarize,
                ProviderOverride = "local",
                EngineOverride = "local-whisper",
                SpeakerLabels = false,
                TargetLanguage = "uk",
            },
        ]);

        var loaded = journal.Load();
        Assert.Equal("job-1", loaded[0].CloudJobId);
        Assert.Equal(id, loaded[0].RecordingId);
        Assert.Equal(QueueJournalEntry.QueueAction.TranscribeDiarize, loaded[1].Action);
        Assert.False(loaded[1].SpeakerLabels);

        var json = JsonDocument.Parse(File.ReadAllText(Paths.ProcessingQueueFile)).RootElement;
        Assert.Equal(id.ToString().ToUpperInvariant(), json[0].GetProperty("recordingID").GetString());
        Assert.Equal("job-1", json[0].GetProperty("cloudJobID").GetString());
        Assert.Equal("transcribeDiarize", json[1].GetProperty("action").GetString());
        Assert.False(json[0].TryGetProperty("providerOverride", out _));
    }

    [Fact]
    public void Mac_journal_decodes_and_an_empty_queue_deletes_the_file()
    {
        File.WriteAllText(Paths.ProcessingQueueFile, """
            [{"recordingID":"6B1E2C4A-9D3F-4E8B-A1C2-3D4E5F607182","action":"translate","targetLanguage":"en","engineOverride":"diduny-cloud","futureKey":1}]
            """);
        var journal = new QueueJournal(Paths.ProcessingQueueFile);
        var entry = Assert.Single(journal.Load());
        Assert.Equal(QueueJournalEntry.QueueAction.Translate, entry.Action);
        Assert.Equal("diduny-cloud", entry.EngineOverride);

        journal.Save([]);
        Assert.False(File.Exists(Paths.ProcessingQueueFile));
        Assert.Empty(journal.Load());

        File.WriteAllText(Paths.ProcessingQueueFile, "[{\"action\":\"nope\"}]");
        Assert.Empty(journal.Load());
    }
}
