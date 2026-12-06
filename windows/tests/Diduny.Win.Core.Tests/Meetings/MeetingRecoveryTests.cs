using Diduny.Win.Core.Library;
using Diduny.Win.Core.Meetings;
using Diduny.Win.Core.Tests.Library;

namespace Diduny.Win.Core.Tests.Meetings;

// Port of: the recovery tests of MeetingLiveLibraryRowTests (DidunyTests/MeetingLiveLibraryRowTests.swift: killed session,
// garbage chunk, partial stitch keeps every chunk) and the launch promotion of
// AppDelegate.promoteOrphanedInProgressMeetings, on spec 03 section 2.4 and spec 08 section 5.3.
public sealed class MeetingRecoveryTests : LibraryTestBase
{
    private readonly RecordingsLibrary library;
    private readonly InProgressRecordingStore store;
    private readonly FakeTranscriptionQueue queue = new();
    private readonly MeetingRecoveryService service;

    public MeetingRecoveryTests()
    {
        library = new RecordingsLibrary(Paths, Options());
        store = new InProgressRecordingStore(Paths.InProgressRecordingsDirectory);
        service = new MeetingRecoveryService(library, store, queue, Clock);
    }

    /// <summary>A meeting folder as a killed process leaves it. Seconds 0 = header only; the last chunk was never
    /// closed (header sizes 0).</summary>
    private Guid Crashed(params double[] chunkSeconds)
    {
        var id = Guid.NewGuid();
        var chunks = new List<InProgressRecordingManifest.ChunkEntry>();
        for (var i = 0; i < chunkSeconds.Length; i++)
        {
            var path = MeetingAudio.WriteChunk(store.ChunkPath(id, i + 1), chunkSeconds[i]);
            var last = i == chunkSeconds.Length - 1;
            if (last)
            {
                MeetingAudio.ZeroDataSize(path);
            }

            chunks.Add(new()
            {
                Index = i + 1,
                Filename = InProgressRecordingStore.ChunkFileName(i + 1),
                ByteCount = new FileInfo(path).Length,
                DurationSeconds = last ? 0 : chunkSeconds[i],
                ClosedAt = last ? null : Now,
            });
        }

        store.WriteManifest(new InProgressRecordingManifest
        {
            Id = id,
            SchemaVersion = 1,
            Type = InProgressRecordingManifest.RecordingTypeKind.Meeting,
            StartedAt = Now.AddMinutes(-10),
            AudioConfig = InProgressRecordingManifest.AudioConfigInfo.MeetingChunks,
            Chunks = chunks,
            LastWriteAt = Now.AddMinutes(-1),
            RecordingInterruptedBySleep = false,
        }, id);
        return id;
    }

    private async Task<IReadOnlyList<Guid>> LaunchAsync()
    {
        await library.LoadAsync(TestContext.Current.CancellationToken);
        return await service.PromoteOrphanedInProgressMeetingsAsync();
    }

    private Recording Row(Guid id) => library.Items.Single(r => r.Id == id);

    [Fact]
    public async Task Kill_just_after_a_rotation_recovers_every_frame_and_removes_the_folder()
    {
        var id = Crashed(2, 0); // chunk_002 was opened: a header, no audio
        Assert.Equal([id], await LaunchAsync());
        var row = Row(id);
        Assert.Equal(ProcessingStatus.NeedsRecovery, row.Status);
        Assert.Equal(Now.AddMinutes(-10), row.CreatedAt);

        Assert.Equal(MeetingRecoveryService.Outcome.Completed, await service.ResolveAsync(id, MeetingRecoveryService.RecoveryAction.SaveAudioOnly));

        row = Row(id);
        Assert.Equal(ProcessingStatus.Unprocessed, row.Status);
        Assert.Equal(RecoverySource.OrphanedSession, row.RecoverySource);
        Assert.EndsWith(".flac", row.AudioFileName, StringComparison.Ordinal);
        Assert.Equal(32000, MeetingWav.FrameCount(library.AudioPath(row)));
        Assert.False(store.Exists(id));
        Assert.Empty(queue.Items);
    }

    [Fact]
    public async Task Kill_mid_chunk_reads_the_unclosed_chunk_through_a_repaired_copy()
    {
        var id = Crashed(2, 1.5);
        await LaunchAsync();
        Assert.Equal(MeetingRecoveryService.Outcome.Completed, await service.ResolveAsync(id, MeetingRecoveryService.RecoveryAction.ProcessNow));
        var row = Row(id);
        Assert.Equal(ProcessingStatus.Processing, row.Status);
        Assert.Equal(56000, MeetingWav.FrameCount(library.AudioPath(row)));
        Assert.Equal([(id, QueueJournalEntry.QueueAction.TranscribeDiarize, (string?)null)], queue.Items);
    }

    [Fact]
    public async Task Corrupt_manifest_still_recovers_from_the_disk_scan()
    {
        var id = Crashed(1, 1, 0.5);
        File.WriteAllText(Path.Combine(store.DirectoryPath(id), InProgressRecordingStore.ManifestFileName), "{ \"id\": ");

        Assert.Equal([id], await LaunchAsync());
        Assert.Equal(RecordingType.Meeting, Row(id).Type);
        Assert.Equal(MeetingRecoveryService.Outcome.Completed, await service.ResolveAsync(id, MeetingRecoveryService.RecoveryAction.SaveAudioOnly));
        Assert.Equal(40000, MeetingWav.FrameCount(library.AudioPath(Row(id))));
        Assert.False(store.Exists(id));
    }

    [Fact]
    public async Task A_chunk_missing_from_the_manifest_is_found_on_disk()
    {
        var id = Crashed(1, 1);
        MeetingAudio.WriteChunk(store.ChunkPath(id, 3), 1); // rotation's manifest update never landed
        var directory = store.DirectoryPath(id);
        Assert.Equal(3, MeetingRecoveryService.ChunkPaths(directory, store.ReadManifest(id)).Count);

        await LaunchAsync();
        Assert.Equal(MeetingRecoveryService.Outcome.Completed, await service.ResolveAsync(id, MeetingRecoveryService.RecoveryAction.SaveAudioOnly));
        Assert.Equal(48000, MeetingWav.FrameCount(library.AudioPath(Row(id))));
    }

    [Fact]
    public async Task An_unreadable_chunk_fails_keeps_the_files_and_says_so_on_the_row()
    {
        var id = Crashed(1, 1);
        File.WriteAllText(store.ChunkPath(id, 2), "garbage that is not audio");
        await LaunchAsync();

        Assert.Equal(MeetingRecoveryService.Outcome.Failed, await service.ResolveAsync(id, MeetingRecoveryService.RecoveryAction.ProcessNow));
        var row = Row(id);
        Assert.Equal(ProcessingStatus.NeedsRecovery, row.Status);
        Assert.Equal(MeetingMessageKeys.RecoveryFailed, row.StatusDetail);
        Assert.True(File.Exists(store.ChunkPath(id, 1)));
        Assert.Empty(Directory.GetFiles(store.DirectoryPath(id), "repaired-*"));
        Assert.Empty(queue.Items);
    }

    [Fact]
    public async Task Discard_removes_the_row_and_the_folder()
    {
        var id = Crashed(1);
        await LaunchAsync();
        Assert.Equal(MeetingRecoveryService.Outcome.Completed, await service.ResolveAsync(id, MeetingRecoveryService.RecoveryAction.Discard));
        Assert.DoesNotContain(library.Items, r => r.Id == id);
        Assert.False(store.Exists(id));
    }

    [Fact]
    public async Task Launch_marks_a_recording_row_needs_recovery_and_skips_the_active_meeting()
    {
        var recording = Crashed(1);
        var active = Crashed(1);
        await library.LoadAsync(TestContext.Current.CancellationToken);
        await library.BeginMeetingRecordingAsync(recording, RecordingType.Meeting, Now.AddMinutes(-5));
        await library.BeginMeetingRecordingAsync(active, RecordingType.Meeting, Now.AddMinutes(-5));

        Assert.Equal([recording], await service.PromoteOrphanedInProgressMeetingsAsync(active));
        Assert.Equal(ProcessingStatus.NeedsRecovery, Row(recording).Status);
        Assert.Equal(ProcessingStatus.Recording, Row(active).Status);
    }

    [Fact]
    public async Task Launch_removes_the_folder_of_a_row_that_already_has_its_audio()
    {
        var id = Crashed(1);
        await LaunchAsync();
        await service.ResolveAsync(id, MeetingRecoveryService.RecoveryAction.SaveAudioOnly);
        store.DirectoryPath(id); // a leftover folder from a cleanup that failed
        Assert.Empty(await service.PromoteOrphanedInProgressMeetingsAsync());
        Assert.False(store.Exists(id));
    }
}
