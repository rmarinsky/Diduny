using Diduny.Win.Core.Library;

namespace Diduny.Win.Core.Tests.Library;

// Port of: the library-storage tests of MeetingLiveLibraryRowTests (DidunyTests/MeetingLiveLibraryRowTests.swift),
// RecordingModelMigrationTests.test_interruptedProcessingResetsToUnprocessedAfterLoad and
// ProcessingReliabilityTests.flushWritesQueuedMetadataToDisk (DidunyTests/ProcessingReliabilityTests.swift),
// plus the start rules of spec 08 section 3.3.
// Skipped from MeetingLiveLibraryRowTests: calendar tests (P7), recovery stitching and chunk tests (P3,
// MeetingRecoveryService), AppDelegate flow tests (cancel, start, provider switching, recoveryDuration), row UI tests.
public sealed class RecordingsLibraryStorageTests : LibraryTestBase
{
    // MARK: - Start rules (spec 08 section 3.3)

    [Fact]
    public void Start_resets_processing_to_unprocessed_and_recording_to_needsRecovery()
    {
        var processingId = Guid.NewGuid();
        var recordingId = Guid.NewGuid();
        var endedId = Guid.NewGuid();
        AudioFile("p.flac");
        WriteMetadata(
        [
            Row(processingId, ProcessingStatus.Processing, "p.flac") with { ErrorMessage = "Interrupted" },
            Row(recordingId, ProcessingStatus.Recording) with { CreatedAt = Now.AddMinutes(-10) },
            Row(endedId, ProcessingStatus.Recording) with { CreatedAt = Now.AddMinutes(-30), EndedAt = Now.AddMinutes(-20) },
        ]);

        var storage = MakeStorage();

        Assert.True(storage.HasLoadedLibrary);
        var processing = storage.Recordings.Single(r => r.Id == processingId);
        Assert.Equal(ProcessingStatus.Unprocessed, processing.Status);
        Assert.Null(processing.ErrorMessage);

        var live = storage.Recordings.Single(r => r.Id == recordingId);
        Assert.Equal(ProcessingStatus.NeedsRecovery, live.Status);
        Assert.Equal(Now, live.EndedAt);
        Assert.Equal(600, live.DurationSeconds);
        Assert.Equal(RecoverySource.OrphanedSession, live.RecoverySource);

        var ended = storage.Recordings.Single(r => r.Id == endedId);
        Assert.Equal(Now.AddMinutes(-20), ended.EndedAt);
        Assert.Equal(600, ended.DurationSeconds);

        // The reset is written back.
        Assert.All(ReadMetadata(), r => Assert.DoesNotContain(r.Status, new[] { ProcessingStatus.Processing, ProcessingStatus.Recording }));
    }

    [Fact]
    public void ResetInterruptedProcessingStates_promotesRecordingToNeedsRecovery()
    {
        var rows = new List<Recording> { Row(Guid.NewGuid(), ProcessingStatus.Recording) };
        Assert.True(RecordingsLibraryStorage.ResetInterruptedProcessingStates(rows, Now));
        Assert.Equal(ProcessingStatus.NeedsRecovery, rows[0].Status);
        Assert.Equal(RecoverySource.OrphanedSession, rows[0].RecoverySource);
        Assert.NotNull(rows[0].EndedAt);
    }

    [Fact]
    public void ResetInterruptedProcessingStates_keepsAKnownDurationAndClampsAFutureStart()
    {
        var rows = new List<Recording>
        {
            Row(Guid.NewGuid(), ProcessingStatus.Recording) with { DurationSeconds = 42 },
            Row(Guid.NewGuid(), ProcessingStatus.Recording) with { CreatedAt = Now.AddSeconds(5) },
        };
        RecordingsLibraryStorage.ResetInterruptedProcessingStates(rows, Now);
        Assert.Equal(42, rows[0].DurationSeconds);
        Assert.Equal(0, rows[1].DurationSeconds);
    }

    [Fact]
    public void InterruptedProcessingResetsToUnprocessedAfterLoad()
    {
        var rows = new List<Recording>
        {
            Row(Guid.NewGuid(), ProcessingStatus.Processing, "prepared.m4a", RecordingType.FileTranscription) with { ErrorMessage = "Interrupted" },
            Row(Guid.NewGuid(), ProcessingStatus.Transcribed, "complete.m4a", RecordingType.FileTranscription) with { TranscriptionText = "Done" },
        };
        Assert.True(RecordingsLibraryStorage.ResetInterruptedProcessingStates(rows, Now));
        Assert.Equal(ProcessingStatus.Unprocessed, rows[0].Status);
        Assert.Null(rows[0].ErrorMessage);
        Assert.Equal(ProcessingStatus.Transcribed, rows[1].Status);
        Assert.Equal("Done", rows[1].TranscriptionText);
    }

    [Fact]
    public void Rows_with_missing_audio_are_dropped_except_in_progress_captures_without_audio()
    {
        var kept = Guid.NewGuid();
        var missing = Guid.NewGuid();
        var live = Guid.NewGuid();
        var noAudioDone = Guid.NewGuid();
        AudioFile("kept.flac");
        WriteMetadata(
        [
            Row(kept, ProcessingStatus.Transcribed, "kept.flac"),
            Row(missing, ProcessingStatus.Transcribed, "gone.flac"),
            Row(live, ProcessingStatus.NeedsRecovery),
            Row(noAudioDone, ProcessingStatus.Transcribed),
        ]);

        var storage = MakeStorage();

        Assert.Equal(new[] { kept, live }.Order(), storage.Recordings.Select(r => r.Id).Order());
        Assert.True(storage.HasLoadedLibrary);
        Assert.False(storage.LoadIsComplete);
    }

    [Fact]
    public void Missing_metadata_file_is_an_empty_loaded_library()
    {
        var storage = MakeStorage();
        Assert.True(storage.HasLoadedLibrary);
        Assert.True(storage.LoadIsComplete);
        Assert.Empty(storage.Recordings);
    }

    [Fact]
    public void Corrupt_metadata_leaves_the_library_not_loaded_and_is_never_overwritten()
    {
        const string corrupt = "[{\"id\": \"not a row\"";
        File.WriteAllText(Paths.RecordingsMetadataFile, corrupt);

        var storage = MakeStorage();

        Assert.False(storage.HasLoadedLibrary);
        Assert.Empty(storage.Recordings);
        Assert.False(storage.AllowsLibraryMutation());
        Assert.Null(storage.SaveRecording([1], new NewRecording { Type = RecordingType.Voice, DurationSeconds = 1 }, forceSave: true));
        Assert.Null(storage.BeginMeetingRecording(Guid.NewGuid(), RecordingType.Meeting));
        storage.PruneExpiredRecordings(Now.AddYears(5));
        Assert.Equal(corrupt, File.ReadAllText(Paths.RecordingsMetadataFile));
    }

    [Fact]
    public void Metadata_is_written_atomically_without_temp_leftovers()
    {
        var storage = MakeStorage();
        var id = SaveVoice(storage);
        Assert.Equal([id], ReadMetadata().Select(r => r.Id));
        Assert.DoesNotContain(Directory.GetFiles(Root), f => f.EndsWith(".tmp", StringComparison.Ordinal));
    }

    // Port of: ProcessingReliabilityTests.flushWritesQueuedMetadataToDisk
    [Fact]
    public void UpdateRecording_reaches_the_disk()
    {
        var storage = MakeStorage();
        var id = SaveVoice(storage);
        storage.UpdateRecording(id, ProcessingStatus.Failed, error: "boom");
        Assert.Equal(ProcessingStatus.Failed, ReadMetadata().Single(r => r.Id == id).Status);
    }

    [Fact]
    public void Save_sets_status_from_text_and_type()
    {
        var storage = MakeStorage();
        var voice = SaveVoice(storage, text: "hello");
        var bare = SaveVoice(storage, text: null);
        var translation = storage.SaveRecording([1], new NewRecording { Type = RecordingType.Translation, DurationSeconds = 1, TranscriptionText = "hola" }, forceSave: true)!.Value;

        Assert.Equal(ProcessingStatus.Transcribed, storage.Recordings.Single(r => r.Id == voice).Status);
        Assert.Equal(ProcessingStatus.Unprocessed, storage.Recordings.Single(r => r.Id == bare).Status);
        Assert.Equal(ProcessingStatus.Translated, storage.Recordings.Single(r => r.Id == translation).Status);
        Assert.Equal(translation, storage.Recordings[0].Id);
        var row = storage.Recordings.Single(r => r.Id == voice);
        Assert.Equal($"{voice.ToString().ToUpperInvariant()}.wav", row.AudioFileName);
        Assert.True(storage.HasPlayableAudio(row));
        Assert.Equal(Now.AddSeconds(2), row.EndedAt);
    }

    [Fact]
    public void Save_from_file_copies_it_and_keeps_its_extension()
    {
        var source = Path.Combine(Root, "meeting.flac");
        File.WriteAllBytes(source, [1, 2, 3, 4]);
        var storage = MakeStorage();
        var id = storage.SaveRecording(source, new NewRecording { Type = RecordingType.Meeting, DurationSeconds = 60 }, forceSave: true)!.Value;
        var row = storage.Recordings.Single();
        Assert.Equal($"{id.ToString().ToUpperInvariant()}.flac", row.AudioFileName);
        Assert.Equal(4, row.FileSizeBytes);
        Assert.True(File.Exists(source));
    }

    [Fact]
    public void Failed_forced_save_removes_the_row_and_its_audio()
    {
        var storage = MakeStorage(Options(metadataWriter: (_, _) => false));
        Assert.Null(storage.SaveRecording([1], new NewRecording { Type = RecordingType.Voice, DurationSeconds = 1 }, forceSave: true));
        Assert.Empty(storage.Recordings);
        Assert.Empty(Directory.GetFiles(Paths.RecordingsDirectory));
    }

    // MARK: - MeetingLiveLibraryRowTests

    [Fact]
    public void BeginMeetingRecording_createsRecordingStatusRowWithoutAudio()
    {
        var storage = MakeStorage();
        var id = Guid.NewGuid();
        var started = DateTimeOffset.FromUnixTimeSeconds(1_700_000_000);
        Assert.Equal(id, storage.BeginMeetingRecording(id, RecordingType.Meeting, started));
        var row = storage.Recordings.Single(r => r.Id == id);
        Assert.Equal(ProcessingStatus.Recording, row.Status);
        Assert.Equal(started, row.CreatedAt);
        Assert.Null(row.EndedAt);
        Assert.Empty(row.AudioFileName);
        Assert.False(storage.HasPlayableAudio(row));
    }

    [Fact]
    public void BeginMeetingRecording_rejectsNonMeetingType() =>
        Assert.Null(MakeStorage().BeginMeetingRecording(Guid.NewGuid(), RecordingType.Voice));

    [Fact]
    public void BeginMeetingRecording_saveFailurePreservesExistingRecoveryRow()
    {
        var fail = false;
        var storage = MakeStorage(Options(metadataWriter: (rows, path) =>
        {
            if (fail)
            {
                return false;
            }

            File.WriteAllBytes(path, LibraryJson.Serialize(rows));
            return true;
        }));
        var id = Guid.NewGuid();
        storage.BeginMeetingRecording(id, RecordingType.Meeting);
        Assert.True(storage.MarkNeedsRecovery(id));
        var existing = storage.Recordings.Single(r => r.Id == id);

        fail = true;
        Assert.Null(storage.BeginMeetingRecording(id, RecordingType.Meeting));
        Assert.Same(existing, storage.Recordings.Single(r => r.Id == id));
    }

    [Fact]
    public void FinalizeInProgressRecording_attachesAudioAndEndedAt()
    {
        var storage = MakeStorage();
        var id = Guid.NewGuid();
        storage.BeginMeetingRecording(id, RecordingType.Meeting);
        var wav = Path.Combine(Root, "source.wav");
        File.WriteAllText(wav, "RIFF....WAVEfmt ");
        var ended = Now.AddMinutes(5);

        Assert.True(storage.FinalizeInProgressRecording(id, wav, 42, ended, ProcessingStatus.Processing));

        var row = storage.Recordings.Single(r => r.Id == id);
        Assert.Equal(ProcessingStatus.Processing, row.Status);
        Assert.Equal(42, row.DurationSeconds);
        Assert.Equal(ended, row.EndedAt);
        Assert.NotEmpty(row.AudioFileName);
        Assert.True(storage.HasPlayableAudio(row));
    }

    [Fact]
    public void MarkNeedsRecovery_setsStatusAndSource()
    {
        var storage = MakeStorage();
        var id = Guid.NewGuid();
        storage.BeginMeetingRecording(id, RecordingType.MeetingTranslation);
        Assert.True(storage.MarkNeedsRecovery(id, Now, 12));
        var row = storage.Recordings.Single(r => r.Id == id);
        Assert.Equal(ProcessingStatus.NeedsRecovery, row.Status);
        Assert.Equal(RecoverySource.OrphanedSession, row.RecoverySource);
        Assert.Equal(12, row.DurationSeconds);
    }

    [Fact]
    public void RecoveryFailureMessageIsShownOnlyWhileRecoveryIsPending()
    {
        var storage = MakeStorage();
        var id = Guid.NewGuid();
        storage.BeginMeetingRecording(id, RecordingType.Meeting);
        storage.UpdateStatusDetail(id, "Reconnecting");
        Assert.Null(storage.Recordings.Single(r => r.Id == id).RecoveryFailureMessage);
        Assert.True(storage.MarkNeedsRecovery(id));
        Assert.Null(storage.Recordings.Single(r => r.Id == id).RecoveryFailureMessage);
        storage.UpdateStatusDetail(id, "Could not recover meeting audio");
        Assert.Equal("Could not recover meeting audio", storage.Recordings.Single(r => r.Id == id).RecoveryFailureMessage);
    }

    [Fact]
    public void CompleteTranscription_adds_a_version_and_keeps_the_old_scalar_transcript()
    {
        var storage = MakeStorage();
        var id = SaveVoice(storage, text: "first");
        Clock.UtcNow = Now.AddMinutes(1);

        Assert.True(storage.CompleteTranscription(id, ProcessingStatus.Transcribed, "second", null, TranscriptVersion.VersionKind.Cloud, provider: "cloud"));

        var row = storage.Recordings.Single();
        Assert.Equal("second", row.TranscriptionText);
        Assert.Equal(Now.AddMinutes(1), row.ProcessedAt);
        Assert.Equal(["first", "second"], row.TranscriptHistory!.Select(v => v.Text));
    }

    [Fact]
    public void Update_restores_the_row_when_the_write_fails_and_keeps_the_id()
    {
        var fail = false;
        var storage = MakeStorage(Options(metadataWriter: (rows, path) =>
        {
            if (fail)
            {
                return false;
            }

            File.WriteAllBytes(path, LibraryJson.Serialize(rows));
            return true;
        }));
        var id = SaveVoice(storage);
        Assert.True(storage.UpdateDetails(id, "  Title  ", " "));
        Assert.Equal("Title", storage.Recordings.Single().Title);
        Assert.Null(storage.Recordings.Single().Description);

        fail = true;
        Assert.False(storage.Update(id, r => r with { Title = "Other" }));
        Assert.Equal("Title", storage.Recordings.Single().Title);
        Assert.False(storage.Update(Guid.NewGuid(), r => r));
        Assert.Throws<InvalidOperationException>(() => storage.Update(id, r => r with { Id = Guid.NewGuid() }));
    }
}
