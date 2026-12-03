using Diduny.Win.Core.Library;

namespace Diduny.Win.Core.Tests.Library;

// The delete journal of spec 08 section 6.
// Port of: the delete tests of MeetingLiveLibraryRowTests (DidunyTests/MeetingLiveLibraryRowTests.swift),
// ProcessingReliabilityTests.deletionRecoveryWithLostFilesStillLoadsTheLibrary / deletionRecoveryWaitsForFilesStillStaged
// (DidunyTests/ProcessingReliabilityTests.swift) and TranscriptionBatchStorageTests.test_startupRestoresRecordingMetadataFromDeletionRecoveryJournal /
// test_appliedDeletionRollbackIsNotReplayedAfterRemovalFailure (DidunyTests/TranscriptionBatchStorageTests.swift).
// Skipped: every batch assertion and the other TranscriptionBatchStorageTests (P9 batches, no batch storage on Windows v1);
// SpeakerLabelsTests.test_library_keepsTracksAndDeletesThemWithTheRecording needs audio compression (tracks deletion is covered here).
// Adapted: the two ProcessingReliabilityTests journals now use paths inside Recordings\ / InProgressRecordings\,
// because Windows refuses any other path (spec 08 section 6; the Mac does not check rollback paths).
public sealed class DeletionJournalTests : LibraryTestBase
{
    private static string Upper(Guid id) => id.ToString().ToUpperInvariant();

    private string InProgressFolder(Guid id)
    {
        var dir = Path.Combine(Paths.InProgressRecordingsDirectory, Upper(id));
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "chunk_001.wav"), "chunk");
        return dir;
    }

    private string Staged(string original) =>
        Path.Combine(Path.GetDirectoryName(original)!, $".{Path.GetFileName(original)}.deleting-{Upper(Guid.NewGuid())}");

    private void AssertNoJournals()
    {
        Assert.False(File.Exists(Paths.DeleteRecoveryJournalFile));
        Assert.False(File.Exists(Paths.DeleteCleanupJournalFile));
        Assert.False(File.Exists(Paths.DeleteCommitJournalFile));
    }

    // MARK: - Happy path

    [Fact]
    public void Delete_removes_rows_audio_tracks_and_in_progress_folder_and_keeps_the_stats()
    {
        var storage = MakeStorage();
        var voice = SaveVoice(storage, text: "one two");
        var tracks = AudioFile($"{Upper(voice)}.tracks.flac");
        var meeting = Guid.NewGuid();
        var folder = InProgressFolder(meeting);
        storage.BeginMeetingRecording(meeting, RecordingType.Meeting);
        Assert.True(storage.MarkNeedsRecovery(meeting));
        var kept = SaveVoice(storage);
        var audio = storage.AudioFilePath(storage.Recordings.Single(r => r.Id == voice));

        Assert.True(storage.DeleteRecordings([voice, meeting]));

        Assert.Equal([kept], storage.Recordings.Select(r => r.Id));
        Assert.Equal([kept], ReadMetadata().Select(r => r.Id));
        Assert.False(File.Exists(audio));
        Assert.False(File.Exists(tracks));
        Assert.False(Directory.Exists(folder));
        AssertNoJournals();
        Assert.DoesNotContain(Directory.GetFileSystemEntries(Paths.RecordingsDirectory), p => Path.GetFileName(p).StartsWith('.'));
        Assert.Equal(2, new RecordingStatistics(storage.UsageStatRows.Where(r => r.Id != kept)).RecordingCount);
    }

    [Fact]
    public void DeleteRecording_removesRecoveryRowWithoutAttachedAudio()
    {
        var storage = MakeStorage();
        var id = Guid.NewGuid();
        storage.BeginMeetingRecording(id, RecordingType.Meeting);
        Assert.True(storage.MarkNeedsRecovery(id));
        Assert.True(storage.DeleteRecordings([id]));
        Assert.DoesNotContain(storage.Recordings, r => r.Id == id);
    }

    [Fact]
    public void DeleteRecording_rejectsActiveMeetingCapture()
    {
        var storage = MakeStorage();
        var id = Guid.NewGuid();
        var folder = InProgressFolder(id);
        storage.BeginMeetingRecording(id, RecordingType.Meeting);

        Assert.False(storage.DeleteRecordings([id]));
        Assert.Contains(storage.Recordings, r => r.Id == id);
        Assert.True(Directory.Exists(folder));
    }

    [Fact]
    public void DeleteCancelledInProgressRecording_removesLiveRowAndRawDirectory()
    {
        var storage = MakeStorage();
        var id = Guid.NewGuid();
        var folder = InProgressFolder(id);
        storage.BeginMeetingRecording(id, RecordingType.Meeting);

        Assert.True(storage.DeleteCancelledInProgressRecording(id));
        Assert.DoesNotContain(storage.Recordings, r => r.Id == id);
        Assert.False(Directory.Exists(folder));
    }

    // MARK: - Failures inside the transaction roll back

    [Fact]
    public void DeleteCanRetryAfterTransientMetadataWriteFailure()
    {
        var failNext = false;
        var storage = MakeStorage(Options(metadataWriter: (rows, path) =>
        {
            if (failNext)
            {
                failNext = false;
                return false;
            }

            AtomicFile.WriteAllBytes(path, LibraryJson.Serialize(rows));
            return true;
        }));
        var id = Guid.NewGuid();
        storage.BeginMeetingRecording(id, RecordingType.Meeting);
        Assert.True(storage.MarkNeedsRecovery(id));
        failNext = true;

        Assert.False(storage.DeleteRecordings([id]));
        Assert.False(File.Exists(Paths.DeleteRecoveryJournalFile));
        Assert.Contains(storage.Recordings, r => r.Id == id);
        Assert.True(storage.DeleteRecordings([id]));
    }

    [Fact]
    public void Commit_write_failure_puts_the_files_and_rows_back()
    {
        var storage = MakeStorage(Options(commitWriter: (_, _) => false));
        var id = SaveVoice(storage);
        var audio = storage.AudioFilePath(storage.Recordings.Single());

        Assert.False(storage.DeleteRecordings([id]));

        Assert.Equal([id], storage.Recordings.Select(r => r.Id));
        Assert.Equal([id], ReadMetadata().Select(r => r.Id));
        Assert.True(File.Exists(audio));
        Assert.False(File.Exists(Paths.DeleteRecoveryJournalFile));
        Assert.False(File.Exists(Paths.DeleteCommitJournalFile));
    }

    [Fact]
    public void DeleteRemainsCommittedWhenRecoveryJournalCannotBeRemoved()
    {
        var storage = MakeStorage(Options(remover: _ => throw new IOException("locked")));
        var id = Guid.NewGuid();
        var folder = InProgressFolder(id);
        storage.BeginMeetingRecording(id, RecordingType.Meeting);

        Assert.True(storage.DeleteCancelledInProgressRecording(id));
        Assert.DoesNotContain(storage.Recordings, r => r.Id == id);
        Assert.False(Directory.Exists(folder));

        var reloaded = MakeStorage();
        Assert.DoesNotContain(reloaded.Recordings, r => r.Id == id);
        AssertNoJournals();
    }

    [Fact]
    public void DeleteDoesNotOverwriteUnresolvedRecoveryJournal()
    {
        var storage = MakeStorage();
        var id = Guid.NewGuid();
        var folder = InProgressFolder(id);
        storage.BeginMeetingRecording(id, RecordingType.Meeting);
        WriteJournal(Paths.DeleteRecoveryJournalFile, new RecordingDeletionRecovery { Recordings = storage.Recordings.ToList(), StagedFiles = [] });
        var journal = File.ReadAllText(Paths.DeleteRecoveryJournalFile);

        Assert.False(storage.DeleteCancelledInProgressRecording(id));
        Assert.Contains(storage.Recordings, r => r.Id == id);
        Assert.True(Directory.Exists(folder));
        Assert.Equal(journal, File.ReadAllText(Paths.DeleteRecoveryJournalFile));
    }

    [Fact]
    public void UnresolvedDeletionJournalBlocksNewRecordingSave()
    {
        var storage = MakeStorage();
        WriteJournal(Paths.DeleteRecoveryJournalFile, new RecordingDeletionRecovery { Recordings = [], StagedFiles = [] });

        Assert.Null(storage.SaveRecording([1], new NewRecording { Type = RecordingType.Meeting, DurationSeconds = 1 }, forceSave: true));
        Assert.Empty(storage.Recordings);
    }

    [Fact]
    public void Unreadable_journal_blocks_every_change()
    {
        var storage = MakeStorage();
        var id = SaveVoice(storage);
        File.WriteAllText(Paths.DeleteCommitJournalFile, "{broken");

        Assert.False(RecordingsLibraryStorage.AllowsMutations(Paths));
        Assert.False(storage.DeleteRecordings([id]));
        Assert.False(storage.UpdateDetails(id, "x", "y"));

        File.Delete(Paths.DeleteCommitJournalFile);
        File.WriteAllText(Paths.DeleteRecoveryJournalFile, "{broken");
        var reloaded = MakeStorage();
        Assert.True(reloaded.HasLoadedLibrary);
        Assert.Null(reloaded.SaveRecording([1], new NewRecording { Type = RecordingType.Voice, DurationSeconds = 1 }, forceSave: true));
        Assert.Equal("{broken", File.ReadAllText(Paths.DeleteRecoveryJournalFile));
    }

    // MARK: - Crash after each step, then start-up recovery

    /// <summary>A library with one voice row (audio + tracks) and one needsRecovery meeting (in-progress folder).</summary>
    private (Recording Voice, Recording Meeting, List<RecordingDeletionStagedFile> Staged) Prepare()
    {
        var voice = Row(Guid.NewGuid(), ProcessingStatus.Transcribed, "", RecordingType.Voice) with { TranscriptionText = "hello" };
        voice = voice with { AudioFileName = $"{Upper(voice.Id)}.flac" };
        var meeting = Row(Guid.NewGuid(), ProcessingStatus.NeedsRecovery);
        var audio = AudioFile(voice.AudioFileName, "voice audio");
        var tracks = AudioFile($"{Upper(voice.Id)}.tracks.flac", "tracks");
        var folder = InProgressFolder(meeting.Id);
        WriteMetadata([voice, meeting]);
        List<RecordingDeletionStagedFile> staged =
        [
            new() { OriginalPath = audio, StagedPath = Staged(audio) },
            new() { OriginalPath = tracks, StagedPath = Staged(tracks) },
            new() { OriginalPath = folder, StagedPath = Staged(folder) },
        ];
        return (voice, meeting, staged);
    }

    private static void StageFiles(IEnumerable<RecordingDeletionStagedFile> staged)
    {
        foreach (var file in staged)
        {
            if (Directory.Exists(file.OriginalPath))
            {
                Directory.Move(file.OriginalPath, file.StagedPath);
            }
            else
            {
                File.Move(file.OriginalPath, file.StagedPath);
            }
        }
    }

    private void AssertRolledBack(Recording voice, Recording meeting, List<RecordingDeletionStagedFile> staged, RecordingsLibraryStorage storage)
    {
        Assert.True(storage.HasLoadedLibrary);
        Assert.Equal(new[] { voice.Id, meeting.Id }.Order(), storage.Recordings.Select(r => r.Id).Order());
        Assert.Equal(new[] { voice.Id, meeting.Id }.Order(), ReadMetadata().Select(r => r.Id).Order());
        Assert.All(staged, f => Assert.True(Path.Exists(f.OriginalPath)));
        Assert.All(staged, f => Assert.False(Path.Exists(f.StagedPath)));
        Assert.Equal("voice audio", File.ReadAllText(staged[0].OriginalPath));
        AssertNoJournals();
        Assert.True(storage.AllowsLibraryMutation());
    }

    [Fact]
    public void Crash_after_step1_journal_written_rolls_back()
    {
        var (voice, meeting, staged) = Prepare();
        WriteJournal(Paths.DeleteRecoveryJournalFile, new RecordingDeletionRecovery { Recordings = [voice, meeting], StagedFiles = staged });

        AssertRolledBack(voice, meeting, staged, MakeStorage());
    }

    [Fact]
    public void Crash_after_step2_files_staged_moves_them_back()
    {
        var (voice, meeting, staged) = Prepare();
        WriteJournal(Paths.DeleteRecoveryJournalFile, new RecordingDeletionRecovery { Recordings = [voice, meeting], StagedFiles = staged });
        StageFiles(staged.Take(2));

        AssertRolledBack(voice, meeting, staged, MakeStorage());
    }

    [Fact]
    public void Crash_after_step3_cleanup_written_moves_back_and_never_deletes_the_files()
    {
        var (voice, meeting, staged) = Prepare();
        WriteJournal(Paths.DeleteRecoveryJournalFile, new RecordingDeletionRecovery { Recordings = [voice, meeting], StagedFiles = staged });
        StageFiles(staged);
        File.WriteAllBytes(Paths.DeleteCleanupJournalFile, LibraryJson.Serialize(staged.Select(f => f.StagedPath).ToList()));

        AssertRolledBack(voice, meeting, staged, MakeStorage());
    }

    [Fact]
    public void Crash_after_step4_metadata_saved_restores_the_rows_from_the_journal()
    {
        var (voice, meeting, staged) = Prepare();
        WriteJournal(Paths.DeleteRecoveryJournalFile, new RecordingDeletionRecovery { Recordings = [voice, meeting], StagedFiles = staged });
        StageFiles(staged);
        File.WriteAllBytes(Paths.DeleteCleanupJournalFile, LibraryJson.Serialize(staged.Select(f => f.StagedPath).ToList()));
        WriteMetadata([]);

        AssertRolledBack(voice, meeting, staged, MakeStorage());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Crash_after_step5_commit_written_finishes_the_delete(bool someFilesAlreadyRemoved)
    {
        var (voice, meeting, staged) = Prepare();
        var journal = new RecordingDeletionRecovery { Recordings = [voice, meeting], StagedFiles = staged };
        WriteJournal(Paths.DeleteRecoveryJournalFile, journal);
        StageFiles(staged);
        File.WriteAllBytes(Paths.DeleteCleanupJournalFile, LibraryJson.Serialize(staged.Select(f => f.StagedPath).ToList()));
        WriteMetadata([]);
        WriteJournal(Paths.DeleteCommitJournalFile, journal);
        if (someFilesAlreadyRemoved)
        {
            File.Delete(staged[0].StagedPath);
            File.Delete(Paths.DeleteRecoveryJournalFile);
        }

        var storage = MakeStorage();

        Assert.True(storage.HasLoadedLibrary);
        Assert.Empty(storage.Recordings);
        Assert.All(staged, f => Assert.False(Path.Exists(f.OriginalPath)));
        Assert.All(staged, f => Assert.False(Path.Exists(f.StagedPath)));
        AssertNoJournals();
    }

    [Fact]
    public void StartupRestoresRecordingMetadataFromDeletionRecoveryJournal()
    {
        var recording = Row(Guid.NewGuid(), ProcessingStatus.Transcribed, "recovered.m4a", RecordingType.FileTranscription) with { Title = "Recovered" };
        var original = Path.Combine(Paths.RecordingsDirectory, recording.AudioFileName);
        var staged = Path.Combine(Paths.RecordingsDirectory, ".recovered.deleting-test");
        AudioFile(".recovered.deleting-test");
        WriteJournal(Paths.DeleteRecoveryJournalFile, new RecordingDeletionRecovery
        {
            Recordings = [recording],
            StagedFiles = [new() { OriginalPath = original, StagedPath = staged }],
        });
        WriteMetadata([]);

        var storage = MakeStorage();

        Assert.Equal([recording.Id], storage.Recordings.Select(r => r.Id));
        Assert.True(File.Exists(original));
        Assert.False(File.Exists(Paths.DeleteRecoveryJournalFile));
    }

    [Fact]
    public void AppliedDeletionRollbackIsNotReplayedAfterRemovalFailure()
    {
        var recovered = Row(Guid.NewGuid(), ProcessingStatus.Unprocessed, "recovered.m4a");
        AudioFile(recovered.AudioFileName);
        WriteJournal(Paths.DeleteRecoveryJournalFile, new RecordingDeletionRecovery { Recordings = [recovered], StagedFiles = [] });
        WriteMetadata([]);
        var failingRemover = Options(remover: _ => throw new IOException("locked"));

        var first = MakeStorage(failingRemover);
        var added = first.SaveRecording([1], new NewRecording { Type = RecordingType.Meeting, DurationSeconds = 1 }, forceSave: true)!.Value;
        var second = MakeStorage(Options(remover: _ => throw new IOException("locked")));

        Assert.Equal(new[] { recovered.Id, added }.Order(), second.Recordings.Select(r => r.Id).Order());
    }

    [Fact]
    public void DeletionRecoveryWithLostFilesStillLoadsTheLibrary()
    {
        var kept = Row(Guid.NewGuid(), ProcessingStatus.Transcribed, "kept.flac");
        var lost = Row(Guid.NewGuid(), ProcessingStatus.Transcribed, "lost.flac");
        AudioFile(kept.AudioFileName);
        var lostPath = Path.Combine(Paths.RecordingsDirectory, lost.AudioFileName);
        WriteMetadata([kept, lost]);
        WriteJournal(Paths.DeleteRecoveryJournalFile, new RecordingDeletionRecovery
        {
            Recordings = [kept, lost],
            StagedFiles = [new() { OriginalPath = lostPath, StagedPath = Staged(lostPath) }],
        });

        var storage = MakeStorage();

        Assert.True(storage.HasLoadedLibrary);
        Assert.Equal([kept.Id], storage.Recordings.Select(r => r.Id));
    }

    [Fact]
    public void DeletionRecoveryWaitsForFilesStillStaged()
    {
        var row = Row(Guid.NewGuid(), ProcessingStatus.Transcribed, "a.flac");
        var staged = AudioFile(".a.flac.deleting-x");
        WriteMetadata([row]);

        // Its original folder does not exist, so moving it back fails and the file stays staged.
        var unreachable = Path.Combine(Paths.InProgressRecordingsDirectory, "a.flac");
        WriteJournal(Paths.DeleteRecoveryJournalFile, new RecordingDeletionRecovery
        {
            Recordings = [row],
            StagedFiles = [new() { OriginalPath = unreachable, StagedPath = staged }],
        });

        var storage = MakeStorage();

        Assert.False(storage.HasLoadedLibrary);
        Assert.True(File.Exists(staged));
        Assert.True(File.Exists(Paths.DeleteRecoveryJournalFile));
        Assert.False(storage.AllowsLibraryMutation());
    }

    // MARK: - Pending cleanup

    [Fact]
    public void StartupRetriesPendingDeletionCleanup()
    {
        var stagedDir = Path.Combine(Paths.InProgressRecordingsDirectory, ".meeting.deleting-test");
        Directory.CreateDirectory(stagedDir);
        File.WriteAllText(Path.Combine(stagedDir, "chunk_001.wav"), "chunk");
        File.WriteAllBytes(Paths.DeleteCleanupJournalFile, LibraryJson.Serialize(new List<string> { stagedDir }));
        WriteMetadata([]);

        MakeStorage();

        Assert.False(Directory.Exists(stagedDir));
        Assert.False(File.Exists(Paths.DeleteCleanupJournalFile));
    }

    [Fact]
    public void NextDeletionAlsoRetriesPreviouslyPendingCleanup()
    {
        var previouslyStaged = Path.Combine(Paths.InProgressRecordingsDirectory, ".previous.deleting-test");
        Directory.CreateDirectory(previouslyStaged);
        var storage = MakeStorage();
        File.WriteAllBytes(Paths.DeleteCleanupJournalFile, LibraryJson.Serialize(new List<string> { previouslyStaged }));
        var id = Guid.NewGuid();
        var current = InProgressFolder(id);
        storage.BeginMeetingRecording(id, RecordingType.Meeting);
        Assert.True(storage.MarkNeedsRecovery(id));

        Assert.True(storage.DeleteRecordings([id]));
        Assert.False(Directory.Exists(previouslyStaged));
        Assert.False(Directory.Exists(current));
        Assert.False(File.Exists(Paths.DeleteCleanupJournalFile));
    }

    // MARK: - Paths outside the owned folders are refused

    [Fact]
    public void StartupRejectsPendingDeletionOutsideOwnedDirectories()
    {
        var unrelated = Path.Combine(Root, ".unrelated.deleting-test");
        File.WriteAllText(unrelated, "keep");
        File.WriteAllBytes(Paths.DeleteCleanupJournalFile, LibraryJson.Serialize(new List<string> { unrelated }));
        WriteMetadata([]);

        MakeStorage();

        Assert.True(File.Exists(unrelated));
        Assert.True(File.Exists(Paths.DeleteCleanupJournalFile));
    }

    [Fact]
    public void Commit_journal_with_a_path_outside_is_refused_and_locks_the_library()
    {
        var outside = Path.Combine(Path.GetTempPath(), $".outside-{Guid.NewGuid():N}.deleting-x");
        File.WriteAllText(outside, "keep");
        try
        {
            WriteMetadata([]);
            WriteJournal(Paths.DeleteCommitJournalFile, new RecordingDeletionRecovery
            {
                Recordings = [],
                StagedFiles = [new() { OriginalPath = Path.Combine(Paths.RecordingsDirectory, "a.flac"), StagedPath = outside }],
            });

            var storage = MakeStorage();

            Assert.True(File.Exists(outside));
            Assert.True(File.Exists(Paths.DeleteCommitJournalFile));
            Assert.False(storage.AllowsLibraryMutation());
        }
        finally
        {
            File.Delete(outside);
        }
    }

    [Theory]
    [InlineData("outsideOriginal")]
    [InlineData("outsideStaged")]
    [InlineData("traversal")]
    public void Recovery_journal_with_a_path_outside_is_refused(string variant)
    {
        var row = Row(Guid.NewGuid(), ProcessingStatus.Transcribed, "a.flac");
        var staged = AudioFile(".a.flac.deleting-x", "staged");
        var outsideFile = Path.Combine(Root, "settings.json");
        File.WriteAllText(outsideFile, "{}");
        WriteMetadata([row]);
        var file = variant switch
        {
            "outsideOriginal" => new RecordingDeletionStagedFile { OriginalPath = outsideFile + ".x", StagedPath = staged },
            "outsideStaged" => new RecordingDeletionStagedFile { OriginalPath = Path.Combine(Paths.RecordingsDirectory, "a.flac"), StagedPath = outsideFile },
            _ => new RecordingDeletionStagedFile
            {
                OriginalPath = Path.Combine(Paths.RecordingsDirectory, "..", "evil.flac"),
                StagedPath = staged,
            },
        };
        WriteJournal(Paths.DeleteRecoveryJournalFile, new RecordingDeletionRecovery { Recordings = [row], StagedFiles = [file] });

        var storage = MakeStorage();

        Assert.False(storage.HasLoadedLibrary);
        Assert.False(storage.AllowsLibraryMutation());
        Assert.True(File.Exists(staged));
        Assert.True(File.Exists(outsideFile));
        Assert.False(File.Exists(outsideFile + ".x"));
        Assert.False(File.Exists(Path.Combine(Root, "evil.flac")));
        Assert.True(File.Exists(Paths.DeleteRecoveryJournalFile));
    }

    [Fact]
    public void Path_checks_accept_only_direct_children_of_the_owned_folders()
    {
        Assert.True(DeletionJournalPaths.IsOwnedStagedPath(Path.Combine(Paths.RecordingsDirectory, ".a.flac.deleting-1"), Paths));
        Assert.True(DeletionJournalPaths.IsOwnedStagedPath(Path.Combine(Paths.InProgressRecordingsDirectory, ".X.deleting-1"), Paths));
        Assert.False(DeletionJournalPaths.IsOwnedStagedPath(Path.Combine(Paths.RecordingsDirectory, "a.flac"), Paths));
        Assert.False(DeletionJournalPaths.IsOwnedStagedPath(Path.Combine(Paths.RecordingsDirectory, "sub", ".a.deleting-1"), Paths));
        Assert.False(DeletionJournalPaths.IsOwnedStagedPath(Path.Combine(Root, ".a.deleting-1"), Paths));
        Assert.False(DeletionJournalPaths.IsOwnedStagedPath(".a.deleting-1", Paths));
        Assert.False(DeletionJournalPaths.IsOwnedStagedPath(Path.Combine(Paths.RecordingsDirectory, "..", "Recordings2", ".a.deleting-1"), Paths));
        Assert.True(DeletionJournalPaths.IsOwnedOriginalPath(Path.Combine(Paths.RecordingsDirectory, "a.flac"), Paths));
        Assert.False(DeletionJournalPaths.IsOwnedOriginalPath(Paths.RecordingsDirectory, Paths));
        Assert.False(DeletionJournalPaths.IsOwnedOriginalPath(Path.Combine(Root, "a.flac"), Paths));
    }
}
