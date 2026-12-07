using System.Text;
using Diduny.Win.Core.Batches;
using Diduny.Win.Core.Library;
using Diduny.Win.Core.Tests.Library;
using Xunit;

namespace Diduny.Win.Core.Tests.Batches;

// Port of: the library cases of TranscriptionBatchStorageTests (DidunyTests/TranscriptionBatchStorageTests.swift,
// origin/main); spec 14 section 13. The two audio-optimization tests are not ported: Windows does not compress
// stored audio (spec 08).
public sealed class BatchLibraryDeletionTests : LibraryTestBase
{
    private RecordingsLibraryStorageOptions WithBatches(
        TranscriptionBatchStorage batches,
        Func<RecordingDeletionRecovery, string, bool>? commitWriter = null,
        Action<string>? remover = null) => new()
        {
            Clock = Clock,
            TimeZone = TimeZoneInfo.Utc,
            BatchStorage = batches,
            DeletionCommitWriter = commitWriter,
            DeletionRecoveryRemover = remover,
        };

    private static Guid Save(RecordingsLibraryStorage store, string audio, string? text = null, RecordingType type = RecordingType.FileTranscription) =>
        store.SaveRecording(Encoding.UTF8.GetBytes(audio), new NewRecording { Type = type, DurationSeconds = 1, TranscriptionText = text }, forceSave: true)
        ?? throw new InvalidOperationException("not saved");

    private string Checkpoint(out string folder)
    {
        folder = Path.Combine(Root, "checkpoint");
        Directory.CreateDirectory(folder);
        var path = Path.Combine(folder, "download.m4a");
        File.WriteAllText(path, "checkpoint");
        return path;
    }

    private static BatchTranscriptionItem ItemWithCheckpoint(Guid recordingId, string checkpoint) =>
        BatchItems.ForFile(BatchTestSupport.TempFile("source.m4a")) with { RecordingId = recordingId, DownloadedAudioUrl = new Uri(checkpoint) };

    [Fact]
    public void Recording_and_batch_deletion_stay_referentially_consistent()
    {
        var batchStore = new TranscriptionBatchStorage(Paths);
        var store = new RecordingsLibraryStorage(Paths, WithBatches(batchStore));
        var firstId = Save(store, "first", "First");
        var secondId = Save(store, "second", "Second");
        var target = batchStore.Create("Target", string.Empty, [firstId, secondId]);
        batchStore.Create("Other", string.Empty, [secondId]);

        Assert.True(store.DeleteRecordings([firstId]));
        Assert.All(batchStore.Batches, b => Assert.DoesNotContain(firstId, b.RecordingIds));

        Assert.True(store.DeleteBatch(batchStore.Batches.Single(b => b.Id == target.Id)));
        Assert.Empty(store.Recordings);
        var remaining = Assert.Single(batchStore.Batches);
        Assert.Empty(remaining.RecordingIds);
    }

    [Fact]
    public void Recording_details_update_through_library_storage()
    {
        var store = new RecordingsLibraryStorage(Paths, WithBatches(new TranscriptionBatchStorage(Paths)));
        var id = Save(store, "audio");

        store.UpdateDetails(id, "  Interview  ", "  Research notes  ");

        var recording = store.Recordings.Single(r => r.Id == id);
        Assert.Equal("Interview", recording.Title);
        Assert.Equal("Research notes", recording.Description);
    }

    [Fact]
    public void Completed_transcriptions_append_history_instead_of_replacing_it()
    {
        var store = new RecordingsLibraryStorage(Paths, WithBatches(new TranscriptionBatchStorage(Paths)));
        var id = store.SaveRecording(Encoding.UTF8.GetBytes("audio"), new NewRecording
        {
            Type = RecordingType.FileTranscription,
            DurationSeconds = 1,
            TranscriptionText = "Cloud original",
            GeneratedTranscriptProvenance = new GeneratedTranscriptProvenance { Provider = "cloud" },
        }, forceSave: true) ?? throw new InvalidOperationException("not saved");

        store.CompleteTranscription(id, ProcessingStatus.Transcribed, "Local revision", null, TranscriptVersion.VersionKind.Local,
            provider: "local", modelIdentifier: "whisper-small");
        store.CompleteTranscription(id, ProcessingStatus.Translated, "Revisión local", null, TranscriptVersion.VersionKind.Translation,
            translationTargetLanguageCode: "es", provider: "cloud", sourceLanguageCode: "en");

        var recording = store.Recordings.Single(r => r.Id == id);
        Assert.Equal("Revisión local", recording.TranscriptionText);
        var history = recording.ResolvedTranscriptHistory;
        Assert.Equal(["Cloud original", "Local revision", "Revisión local"], history.Select(v => v.Text));
        Assert.Equal(
            [TranscriptVersion.VersionKind.Cloud, TranscriptVersion.VersionKind.Local, TranscriptVersion.VersionKind.Translation],
            history.Select(v => v.Kind));
        Assert.Equal("whisper-small", history[1].ModelIdentifier);
        Assert.Equal("en", history[2].SourceLanguageCode);
        Assert.Equal("es", history[2].TargetLanguageCode);
    }

    [Fact]
    public void Deleting_recording_removes_stored_media_checkpoint_and_batch_references()
    {
        var checkpoint = Checkpoint(out var checkpointFolder);
        var batchStore = new TranscriptionBatchStorage(Paths);
        var store = new RecordingsLibraryStorage(Paths, WithBatches(batchStore));
        var id = Save(store, "audio");
        var storedMedia = store.AudioFilePath(store.Recordings.Single());
        var batch = batchStore.Create("Delete", string.Empty, [id]);
        batchStore.ReplaceWorkItems([ItemWithCheckpoint(id, checkpoint)], batch.Id);

        Assert.True(store.DeleteRecordings([id]));

        Assert.False(File.Exists(storedMedia));
        Assert.False(Directory.Exists(checkpointFolder));
        Assert.All(batchStore.Batches, b => Assert.DoesNotContain(id, b.RecordingIds));
        Assert.False(File.Exists(Paths.DeleteCommitJournalFile));
    }

    [Fact]
    public void Commit_failure_restores_batch_reference_without_deleting_checkpoint()
    {
        var checkpoint = Checkpoint(out _);
        var batchStore = new TranscriptionBatchStorage(Paths);
        var store = new RecordingsLibraryStorage(Paths, WithBatches(batchStore, commitWriter: (_, _) => false));
        var id = Save(store, "audio");
        var batch = batchStore.Create("Protected", string.Empty, [id]);
        batchStore.ReplaceWorkItems([ItemWithCheckpoint(id, checkpoint)], batch.Id);

        Assert.False(store.DeleteRecordings([id]));

        Assert.True(File.Exists(checkpoint));
        Assert.Equal([id], batchStore.Batches[0].RecordingIds);
        Assert.Equal(new Uri(checkpoint), batchStore.Batches[0].WorkItems?[0].DownloadedAudioUrl);
        Assert.Equal([id], new TranscriptionBatchStorage(Paths).Batches[0].RecordingIds);
    }

    [Fact]
    public void Startup_finishes_checkpoint_cleanup_persisted_in_commit_journal()
    {
        var checkpoint = Checkpoint(out var checkpointFolder);
        WriteJournal(Paths.DeleteCommitJournalFile, new RecordingDeletionRecovery
        {
            Recordings = [],
            StagedFiles = [],
            DeferredBatchArtifactPaths = [checkpoint],
        });
        File.WriteAllText(Paths.RecordingsMetadataFile, "[]");
        var batchStore = new TranscriptionBatchStorage(Paths);

        _ = new RecordingsLibraryStorage(Paths, WithBatches(batchStore));

        Assert.False(Directory.Exists(checkpointFolder));
        Assert.False(File.Exists(Paths.DeleteCommitJournalFile));
    }

    /// <summary>Windows: a checkpoint outside the temp root keeps the commit journal and the library locked.</summary>
    [Fact]
    public void Commit_journal_with_a_checkpoint_outside_the_temp_root_locks_the_library()
    {
        WriteJournal(Paths.DeleteCommitJournalFile, new RecordingDeletionRecovery
        {
            Recordings = [],
            StagedFiles = [],
            DeferredBatchArtifactPaths = [Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "not-a-checkpoint")],
        });
        File.WriteAllText(Paths.RecordingsMetadataFile, "[]");

        var store = new RecordingsLibraryStorage(Paths, WithBatches(new TranscriptionBatchStorage(Paths)));

        Assert.True(File.Exists(Paths.DeleteCommitJournalFile));
        Assert.False(RecordingsLibraryStorage.AllowsMutations(Paths));
        Assert.False(store.AllowsLibraryMutation());
    }

    [Fact]
    public void Failed_recording_metadata_write_keeps_recording_file_and_batch_reference()
    {
        var batchStore = new TranscriptionBatchStorage(Paths);
        var store = new RecordingsLibraryStorage(Paths, WithBatches(batchStore));
        var id = Save(store, "audio");
        var recording = store.Recordings.Single();
        batchStore.Create("Protected", string.Empty, [id]);
        File.Delete(Paths.RecordingsMetadataFile);
        Directory.CreateDirectory(Paths.RecordingsMetadataFile);

        Assert.False(store.DeleteRecordings([id]));

        Assert.Contains(store.Recordings, r => r.Id == id);
        Assert.True(File.Exists(store.AudioFilePath(recording)));
        Assert.Equal([id], batchStore.Batches[0].RecordingIds);
        Assert.True(File.Exists(Paths.DeleteRecoveryJournalFile));
    }

    [Fact]
    public void Immediate_save_after_startup_preserves_existing_recording_metadata()
    {
        var existing = Row(Guid.NewGuid(), ProcessingStatus.Transcribed, "existing.wav", RecordingType.FileTranscription) with
        {
            DurationSeconds = 1,
            FileSizeBytes = 8,
            TranscriptionText = "Existing",
        };
        AudioFile(existing.AudioFileName, "existing");
        WriteMetadata([existing]);

        var store = new RecordingsLibraryStorage(Paths, WithBatches(new TranscriptionBatchStorage(Paths)));
        var newId = Save(store, "new", "New");

        Assert.Equal(new HashSet<Guid> { existing.Id, newId }, ReadMetadata().Select(r => r.Id).ToHashSet());
    }

    /// <summary>Spec 14 section 13 acceptance: a delete stopped between the journal and the commit restores both files.</summary>
    [Fact]
    public void Startup_restores_recording_metadata_and_batches_from_deletion_recovery_journal()
    {
        var recording = Row(Guid.NewGuid(), ProcessingStatus.Transcribed, "recovered.m4a", RecordingType.FileTranscription) with
        {
            DurationSeconds = 1,
            FileSizeBytes = 5,
            TranscriptionText = "Recovered",
            Title = "Recovered",
        };
        var original = Path.Combine(Paths.RecordingsDirectory, recording.AudioFileName);
        var staged = AudioFile(".recovered.deleting-test", "audio");
        var recoveredBatch = new TranscriptionBatch
        {
            Id = Guid.NewGuid(),
            Name = "Recovered batch",
            CreatedAt = BatchTestSupport.Epoch1700,
            RecordingIds = [recording.Id],
        };
        WriteJournal(Paths.DeleteRecoveryJournalFile, new RecordingDeletionRecovery
        {
            Recordings = [recording],
            Batches = [recoveredBatch],
            StagedFiles = [new RecordingDeletionStagedFile { OriginalPath = original, StagedPath = staged }],
        });
        File.WriteAllText(Paths.RecordingsMetadataFile, "[]");
        var batchStore = new TranscriptionBatchStorage(Paths);

        var store = new RecordingsLibraryStorage(Paths, WithBatches(batchStore));

        Assert.Equal([recording.Id], store.Recordings.Select(r => r.Id));
        Assert.Equal(BatchTestSupport.Json<IReadOnlyList<TranscriptionBatch>>([recoveredBatch]), BatchTestSupport.Json(batchStore.Batches));
        Assert.Equal([recording.Id], new TranscriptionBatchStorage(Paths).Batches.Single().RecordingIds);
        Assert.True(File.Exists(original));
        Assert.False(File.Exists(Paths.DeleteRecoveryJournalFile));
    }

    [Fact]
    public void Applied_deletion_rollback_is_not_replayed_after_removal_failure()
    {
        var recovered = Row(Guid.NewGuid(), ProcessingStatus.Unprocessed, "recovered.m4a") with { DurationSeconds = 1, FileSizeBytes = 5 };
        AudioFile(recovered.AudioFileName, "audio");
        WriteJournal(Paths.DeleteRecoveryJournalFile, new RecordingDeletionRecovery { Recordings = [recovered], StagedFiles = [] });
        File.WriteAllText(Paths.RecordingsMetadataFile, "[]");
        var batchStore = new TranscriptionBatchStorage(Paths);
        void FailingRemover(string path) => throw new IOException("no permission");

        var firstLoad = new RecordingsLibraryStorage(Paths, WithBatches(batchStore, remover: FailingRemover));
        var addedId = Save(firstLoad, "new", type: RecordingType.Meeting);
        var secondLoad = new RecordingsLibraryStorage(Paths, WithBatches(batchStore, remover: FailingRemover));

        Assert.Equal(new HashSet<Guid> { recovered.Id, addedId }, secondLoad.Recordings.Select(r => r.Id).ToHashSet());
    }

    /// <summary>The journal keeps the batches in the Mac form, so either app can recover the other's delete.</summary>
    [Fact]
    public void Recovery_journal_writes_batches_with_mac_names()
    {
        var batchStore = new TranscriptionBatchStorage(Paths);
        RecordingDeletionRecovery? committed = null;
        var store = new RecordingsLibraryStorage(Paths, WithBatches(batchStore, commitWriter: (journal, _) =>
        {
            committed = journal;
            return false;
        }));
        var id = Save(store, "audio");
        batchStore.Create("Named", string.Empty, [id]);

        Assert.False(store.DeleteRecordings([id]));

        var json = Encoding.UTF8.GetString(LibraryJson.Serialize(committed));
        Assert.Contains("\"batches\":[", json, StringComparison.Ordinal);
        Assert.Contains("\"recordingIDs\":[", json, StringComparison.Ordinal);
        Assert.Contains("\"deferredBatchArtifactPaths\":[]", json, StringComparison.Ordinal);
    }
}
