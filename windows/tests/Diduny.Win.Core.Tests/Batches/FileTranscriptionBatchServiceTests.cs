using Diduny.Win.Core.Batches;
using Diduny.Win.Core.Engines;
using Diduny.Win.Core.Engines.Switch;
using Diduny.Win.Core.Library;
using Diduny.Win.Core.Meetings;
using Diduny.Win.Core.Settings;
using Xunit;
using static Diduny.Win.Core.Tests.Batches.BatchServiceTestSupport;
using static Diduny.Win.Core.Tests.Batches.BatchTestSupport;

namespace Diduny.Win.Core.Tests.Batches;

// Port of: FileTranscriptionBatchServiceTests (DidunyTests/RemoteMediaTests.swift, origin/main with PR #128).
// Each test runs on one thread with its own SynchronizationContext, as the Mac tests run on the main actor.
public sealed class FileTranscriptionBatchServiceTests
{
    private static FileTranscriptionBatchService Service(
        IImportedMediaPreparer? preparer = null,
        IFileBatchTranscriber? transcriber = null,
        IBatchRecordingStore? store = null,
        IRemoteMediaExtractor? extractor = null,
        Func<BrowserSessionChoice?>? session = null,
        Func<bool>? authorized = null,
        IBatchPersistence? persistence = null,
        Func<FileTranscriptionSettingsSnapshot>? settings = null,
        Action? sound = null) => new(
            preparer ?? new BatchTestPreparer(),
            transcriber ?? new BatchTestTranscriber(),
            store ?? new BatchTestRecordingStore(),
            settings ?? (() => TestValue),
            sound ?? (() => { }),
            extractor,
            session,
            authorized,
            persistence);

    private static IReadOnlyList<BatchItemStatus> Statuses(FileTranscriptionBatchService service) => [.. service.Items.Select(i => i.Status)];

    private static IReadOnlyList<string> SourceNames(FileTranscriptionBatchService service) =>
        [.. service.Items.Select(i => Path.GetFileName(i.SourcePath()))];

    [Fact]
    public void Add_skips_duplicate_urls_within_active_batch() => SingleThreadContext.Run(() =>
    {
        var service = Service();
        var first = Tmp("first.mov");

        service.AddFiles([first, first, Tmp("second.mp3")]);

        Assert.Equal([first, Tmp("second.mp3")], service.Items.Select(i => i.SourcePath()));
        return Task.CompletedTask;
    });

    [Fact]
    public void Add_remote_sources_skips_repeated_canonical_video_ids() => SingleThreadContext.Run(() =>
    {
        var service = Service(extractor: new BatchTestRemoteExtractor(), session: Chrome);
        var source = YouTube("dQw4w9WgXcQ");

        service.AddRemoteSources([source, source]);

        Assert.Single(service.Items);
        Assert.Equal("dQw4w9WgXcQ", service.Items[0].RemoteSource?.MediaId);
        return Task.CompletedTask;
    });

    [Fact]
    public void Begin_remote_batch_requires_authorized_browser_session_before_adding_work() => SingleThreadContext.Run(() =>
    {
        var service = Service(extractor: new BatchTestRemoteExtractor(), session: () => null, authorized: () => true);

        var accepted = service.BeginRemote([YouTube("dQw4w9WgXcQ")]);

        Assert.False(accepted);
        Assert.Empty(service.Items);
        Assert.Equal("Select a browser session to transcribe YouTube URLs.", service.BatchError);
        return Task.CompletedTask;
    });

    [Fact]
    public void Remote_authorization_pauses_whole_batch_and_explicit_retry_completes() => SingleThreadContext.Run(async () =>
    {
        var extractor = new BatchTestRemoteExtractor(metadataAuthorizationFailureCount: 1);
        var service = Service(extractor: extractor, session: Chrome);

        service.BeginRemote([YouTube("dQw4w9WgXcQ"), YouTube("aqz-KE-bpKQ")]);
        await WaitUntil(() => !service.IsProcessing && service.Items.All(i => i.Status == BatchItemStatus.AuthorizationPaused));

        Assert.Equal(0, extractor.DownloadCallCount);
        service.RetryAuthorization();
        await WaitUntil(() => !service.IsProcessing && service.CompletedCount == 2);

        Assert.Equal([BatchItemStatus.Completed, BatchItemStatus.Completed], Statuses(service));
        Assert.True(extractor.MetadataCallCount >= 3);
    });

    [Fact]
    public void Cookie_recovery_pauses_then_uses_changed_profile_and_checks_metadata_again() => SingleThreadContext.Run(async () =>
    {
        var extractor = new BatchTestRemoteExtractor(metadataAuthorizationFailureCount: 1)
        {
            AuthorizationFailure = RemoteMediaFailure.BrowserCookiesUnavailable,
        };
        var session = new BrowserSession(BrowserKind.Chrome, "Default", null);
        var service = Service(extractor: extractor, session: () => new BrowserSessionChoice(session));

        service.BeginRemote([YouTube("dQw4w9WgXcQ")]);
        await WaitUntil(() => !service.IsProcessing);
        Assert.Equal(BatchItemStatus.AuthorizationPaused, service.Items[0].Status);
        Assert.Equal(BatchText.English.Describe(new RemoteMediaException(RemoteMediaFailure.BrowserCookiesUnavailable)), service.Items[0].ErrorMessage);
        session = new BrowserSession(BrowserKind.Edge, "Profile 2", null);
        service.RetryAuthorization();
        await WaitUntil(() => !service.IsProcessing);

        Assert.Equal(1, service.CompletedCount);
        Assert.Equal([new BrowserSession(BrowserKind.Chrome, "Default", null), session], extractor.MetadataSessions);
    });

    [Fact]
    public void Resuming_paused_caption_recovery_preserves_generated_transcript() => SingleThreadContext.Run(async () =>
    {
        var item = BatchItems.ForRemote(YouTube("dQw4w9WgXcQ")) with
        {
            Status = BatchItemStatus.AuthorizationPaused,
            RemoteArtifactWork = RemoteArtifactWork.CaptionsOnly,
            TranscriptionText = "Existing generated transcript",
            CaptionErrorMessage = "Caption access failed",
        };
        var batch = Batch("Paused captions", isProcessingClosed: true, workItems: [item]);
        var transcriber = new BatchTestTranscriber();
        var caption = Caption("Source captions", "uk");
        var service = Service(
            transcriber: transcriber,
            extractor: new BatchTestRemoteExtractor(caption: caption),
            session: () => new BrowserSessionChoice(new BrowserSession(BrowserKind.Chrome, null, null)));

        service.Resume(batch, new HashSet<Guid> { item.Id });
        await WaitUntil(() => !service.IsProcessing);

        Assert.Equal(BatchItemStatus.Completed, service.Items[0].Status);
        Assert.Equal("Existing generated transcript", service.Items[0].TranscriptionText);
        Assert.Equal([caption], service.Items[0].SourceCaptionArtifacts);
        Assert.Empty(transcriber.TranscribedFileNames);
    });

    [Fact]
    public void Remote_authorization_pause_is_persisted_for_restart() => SingleThreadContext.Run(async () =>
    {
        var directory = Path.Combine(Path.GetTempPath(), "BatchAuthorizationPersistence-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var batchStore = new TranscriptionBatchStorage(new AppPaths(directory));
            var service = Service(
                extractor: new BatchTestRemoteExtractor(captionAuthorizationFailureCount: 1),
                session: Chrome,
                persistence: batchStore);

            service.BeginRemote([YouTube("dQw4w9WgXcQ")]);
            await WaitUntil(() => service.Items.Count > 0 && service.Items[0].Status == BatchItemStatus.AuthorizationPaused);
            await WaitUntil(() => !service.IsProcessing);

            var reloaded = new TranscriptionBatchStorage(new AppPaths(directory));
            Assert.Equal(BatchItemStatus.AuthorizationPaused, reloaded.Batches[0].WorkItems?[0].Status);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    });

    [Fact]
    public void Stop_batch_during_remote_preflight_marks_items_cancelled_without_acquisition() => SingleThreadContext.Run(async () =>
    {
        var extractor = new BatchTestRemoteExtractor(metadataDelayMilliseconds: 500);
        var service = Service(extractor: extractor, session: Chrome);

        service.BeginRemote([YouTube("dQw4w9WgXcQ")]);
        await WaitUntil(() => service.Items[0].Status == BatchItemStatus.CheckingLink);
        service.CancelAll();
        await WaitUntil(() => !service.IsProcessing);

        Assert.Equal(BatchItemStatus.Cancelled, service.Items[0].Status);
        Assert.Equal(0, extractor.DownloadCallCount);
    });

    [Fact]
    public void Stop_batch_cancels_metadata_requests_waiting_for_permit() => SingleThreadContext.Run(async () =>
    {
        var extractor = new BatchTestRemoteExtractor(metadataDelayMilliseconds: 500);
        var service = Service(extractor: extractor, session: Chrome);
        string[] ids = ["dQw4w9WgXcQ", "aqz-KE-bpKQ", "M7lc1UVf-VE", "jNQXAC9IVRw"];

        service.BeginRemote([.. ids.Select(YouTube)]);
        await WaitUntil(() => extractor.MetadataCallCount == 3);
        service.CancelAll();
        await WaitUntil(() => !service.IsProcessing);
        await Task.Delay(100);

        Assert.Equal(3, extractor.MetadataCallCount);
        Assert.Equal(0, extractor.DownloadCallCount);
        Assert.All(service.Items, i => Assert.Equal(BatchItemStatus.Cancelled, i.Status));
    });

    [Fact]
    public void Remote_caption_survives_generated_transcript_failure_as_partial_result() => SingleThreadContext.Run(async () =>
    {
        var caption = Caption("Provider captions", "uk");
        var service = Service(
            transcriber: new BatchTestTranscriber(failureCount: 1),
            extractor: new BatchTestRemoteExtractor(caption: caption),
            session: Chrome);

        service.BeginRemote([YouTube("dQw4w9WgXcQ")]);
        await WaitUntil(() => !service.IsProcessing && service.FinishedCount == 1);

        Assert.Equal(BatchItemStatus.PartialResult, service.Items[0].Status);
        Assert.Equal([caption], service.Items[0].SourceCaptionArtifacts);
        Assert.Null(service.Items[0].TranscriptionText);
    });

    [Fact]
    public void Remote_transcription_persists_timed_phrase_segments() => SingleThreadContext.Run(async () =>
    {
        TimedTranscriptSegment[] segments = [new() { StartMilliseconds = 1200, EndMilliseconds = 2000, Text = "First thought." }];
        var store = new BatchTestRecordingStore(storesRemoteAudio: true);
        var service = Service(
            transcriber: new BatchTestTranscriber(transcript: new BatchTranscript("First thought.", segments)),
            store: store,
            extractor: new BatchTestRemoteExtractor(),
            session: Chrome);

        service.BeginRemote([YouTube("dQw4w9WgXcQ")]);
        await WaitUntil(() => !service.IsProcessing && service.FinishedCount == 1);

        Assert.Equal("First thought.", store.CompletedTranscript?.Text);
        Assert.Equal(segments, store.CompletedTranscript?.Segments);
    });

    [Fact]
    public void Remote_caption_retry_does_not_regenerate_completed_transcript() => SingleThreadContext.Run(async () =>
    {
        var caption = Caption("Provider captions", "uk");
        var extractor = new BatchTestRemoteExtractor(caption: caption, captionFailureCount: 1);
        var transcriber = new BatchTestTranscriber();
        var store = new BatchTestRecordingStore(storesRemoteAudio: true);
        var service = Service(transcriber: transcriber, store: store, extractor: extractor, session: Chrome);

        service.BeginRemote([YouTube("dQw4w9WgXcQ")]);
        await WaitUntil(() => !service.IsProcessing && service.FinishedCount == 1);
        Assert.Equal(BatchItemStatus.PartialResult, service.Items[0].Status);
        Assert.NotNull(service.Items[0].TranscriptionText);

        service.RetryFailed();
        await WaitUntil(() => !service.IsProcessing && service.CompletedCount == 1);

        Assert.Single(transcriber.TranscribedFileNames);
        Assert.Equal([caption], service.Items[0].SourceCaptionArtifacts);
        Assert.Equal([caption], store.UpdatedCaptionArtifacts);
    });

    [Fact]
    public void Remote_acquisition_never_exceeds_two_concurrent_downloads() => SingleThreadContext.Run(async () =>
    {
        var extractor = new BatchTestRemoteExtractor(downloadDelayMilliseconds: 80);
        var service = Service(transcriber: new BatchTestTranscriber(delayMilliseconds: 80), extractor: extractor, session: Chrome);
        string[] ids = ["dQw4w9WgXcQ", "aqz-KE-bpKQ", "M7lc1UVf-VE", "jNQXAC9IVRw"];

        service.BeginRemote([.. ids.Select(YouTube)]);
        await WaitUntil(() => !service.IsProcessing && service.CompletedCount == 4);

        Assert.Equal(2, extractor.MaximumConcurrentDownloadCount);
    });

    [Fact]
    public void Add_remote_source_reuses_provider_identity_without_acquisition() => SingleThreadContext.Run(() =>
    {
        var source = YouTube("dQw4w9WgXcQ");
        var recordingId = Guid.NewGuid();
        var extractor = new BatchTestRemoteExtractor();
        var store = new BatchTestRecordingStore(
            remoteDuplicate: new BatchTranscriptionDuplicate(recordingId, "Existing transcript", 90, [Caption("Existing captions", "en")]),
            matchingRemoteMediaId: source.MediaId);
        var service = Service(store: store, extractor: extractor, session: Chrome);

        service.BeginRemote([source]);

        Assert.Equal(BatchItemStatus.Duplicate, service.Items[0].Status);
        Assert.Equal(recordingId, service.Items[0].RecordingId);
        Assert.Equal(0, extractor.MetadataCallCount);
        return Task.CompletedTask;
    });

    [Fact]
    public void Begin_batch_persists_reused_membership_and_closes_finished_batch() => SingleThreadContext.Run(() =>
    {
        var source = YouTube("dQw4w9WgXcQ");
        var recordingId = Guid.NewGuid();
        var batchStore = new BatchTestPersistence();
        var service = Service(
            store: new BatchTestRecordingStore(
                remoteDuplicate: new BatchTranscriptionDuplicate(recordingId, "Existing transcript", 90, [Caption("Captions", "en")]),
                matchingRemoteMediaId: source.MediaId),
            extractor: new BatchTestRemoteExtractor(),
            session: Chrome,
            persistence: batchStore);

        service.BeginBatch([], [source], "Research", "Reused source", []);

        Assert.Equal("Research", batchStore.CreatedName);
        Assert.Equal("Reused source", batchStore.CreatedDescription);
        Assert.Equal([recordingId], batchStore.RecordingIds);
        Assert.True(batchStore.DidClose);
        Assert.Equal(batchStore.BatchId, service.LastCreatedBatchId);

        service.AddFiles([Tmp("late.m4a")]);
        Assert.Single(service.Items);
        Assert.Equal("late.m4a", Path.GetFileName(service.Items[0].SourcePath()));
        Assert.Equal(2, batchStore.CreateCount);
        return Task.CompletedTask;
    });

    [Fact]
    public void Begin_batch_rejects_overlapping_batch() => SingleThreadContext.Run(async () =>
    {
        var transcriber = new BatchTestTranscriber(waitsForRelease: true);
        var batchStore = new BatchTestPersistence();
        var service = Service(transcriber: transcriber, persistence: batchStore);

        Assert.True(service.BeginFiles([Tmp("first.m4a")]));
        await WaitUntil(() => transcriber.TranscribedFileNames.SequenceEqual(["first.m4a"]));
        Assert.Equal(batchStore.BatchId, service.ActiveBatchId);
        var accepted = service.BeginFiles([Tmp("second.m4a")]);

        Assert.False(accepted);
        Assert.Equal(1, batchStore.CreateCount);
        Assert.Equal(["first.m4a"], SourceNames(service));
        transcriber.ReleaseAll();
        await WaitUntil(() => !service.IsProcessing);
    });

    [Fact]
    public void Append_to_active_batch_adds_work_without_opening_another_batch() => SingleThreadContext.Run(async () =>
    {
        var transcriber = new BatchTestTranscriber(waitsForRelease: true);
        var batchStore = new BatchTestPersistence();
        var service = Service(transcriber: transcriber, persistence: batchStore);

        Assert.True(service.BeginFiles([Tmp("first.m4a")]));
        await WaitUntil(() => transcriber.TranscribedFileNames.SequenceEqual(["first.m4a"]));

        var accepted = service.Append(Batch("Active", id: batchStore.BatchId), new BatchSources([Tmp("second.m4a")], [], []));

        Assert.True(accepted);
        Assert.Equal(1, batchStore.CreateCount);
        Assert.Equal(["first.m4a", "second.m4a"], SourceNames(service));
        transcriber.ReleaseAll();
        await WaitUntil(() => transcriber.TranscribedFileNames.Count == 2);
        transcriber.ReleaseAll();
        await WaitUntil(() => !service.IsProcessing);
    });

    /// <summary>A user without a model got the error, downloaded the model, and could not create a batch until a restart.</summary>
    [Fact]
    public void Preflight_refusal_creates_no_batch_so_the_next_attempt_works() => SingleThreadContext.Run(async () =>
    {
        var batchStore = new BatchTestPersistence();
        var transcriber = new BatchTestTranscriber(preflightError: "Download a model first.");
        var service = Service(transcriber: transcriber, persistence: batchStore);

        Assert.False(service.BeginFiles([Tmp("first.m4a")]));
        Assert.Equal("Download a model first.", service.BatchError);
        Assert.Equal(0, batchStore.CreateCount);
        Assert.Empty(service.Items);

        transcriber.PreflightErrorMessage = null;
        Assert.True(service.BeginFiles([Tmp("second.m4a")]));
        Assert.Null(service.BatchError);
        Assert.Equal(1, batchStore.CreateCount);
        Assert.Equal(["second.m4a"], SourceNames(service));
        await WaitUntil(() => !service.IsProcessing);
    });

    [Fact]
    public void Begin_batch_transcribes_with_the_engine_picked_in_the_window() => SingleThreadContext.Run(async () =>
    {
        var transcriber = new BatchTestTranscriber();
        var service = Service(transcriber: transcriber);
        var picked = FileTranscriptionSettingsSnapshot.Snapshot(FileEngineOption.Whisper("ggml-small"), ["uk"]);

        Assert.True(service.BeginBatch([Tmp("first.m4a")], [], string.Empty, string.Empty, [], picked));
        await WaitUntil(() => !service.IsProcessing);

        Assert.Equal(["ggml-small"], transcriber.ReceivedSettings.Select(s => s.LocalModelName));
        Assert.Equal([FileTranscriptionProvider.Local], transcriber.ReceivedSettings.Select(s => s.Provider));
    });

    /// <summary>Windows: the contract's <see cref="EngineChoice"/> keeps the language hints of the current settings.</summary>
    [Fact]
    public void Contract_begin_batch_uses_the_picked_engine_choice() => SingleThreadContext.Run(async () =>
    {
        var transcriber = new BatchTestTranscriber();
        var service = Service(transcriber: transcriber, settings: () => TestValue with { LanguageHints = ["uk"] });

        Assert.True(service.BeginBatch(new BatchSources([Tmp("first.m4a")], [], []), "Name", string.Empty, new EngineChoice(MeetingEngineIds.Whisper, "ggml-small")));
        await WaitUntil(() => !service.IsProcessing);

        var received = Assert.Single(transcriber.ReceivedSettings);
        Assert.Equal(FileTranscriptionProvider.Local, received.Provider);
        Assert.Equal("ggml-small", received.LocalModelName);
        Assert.Equal(["uk"], received.LanguageHints);
    });

    [Fact]
    public void Remote_retry_reuses_downloaded_audio_after_preparation_failure() => SingleThreadContext.Run(async () =>
    {
        var extractor = new BatchTestRemoteExtractor();
        var service = Service(
            preparer: new BatchTestPreparer(new HashSet<string> { "dQw4w9WgXcQ.m4a" }),
            extractor: extractor,
            session: Chrome,
            persistence: new BatchTestPersistence());

        service.BeginRemote([YouTube("dQw4w9WgXcQ")]);
        await WaitUntil(() => !service.IsProcessing);
        service.RetryFailed();
        await WaitUntil(() => !service.IsProcessing);

        Assert.Equal(1, extractor.DownloadCallCount);
    });

    [Fact]
    public void Retry_resumes_submitted_cloud_job_without_uploading_again() => SingleThreadContext.Run(async () =>
    {
        var transcriber = new BatchTestTranscriber(failureCount: 1, failure: new JobInterruptedTestException());
        var service = Service(transcriber: transcriber, persistence: new BatchTestPersistence());

        service.BeginFiles([Tmp("upload.m4a")]);
        await WaitUntil(() => !service.IsProcessing);
        service.RetryFailed();
        await WaitUntil(() => !service.IsProcessing);

        Assert.Equal([null, "test-job"], transcriber.ReceivedResumeJobIds);
    });

    [Fact]
    public void Retry_after_failed_cloud_job_uploads_again_instead_of_resuming_it() => SingleThreadContext.Run(async () =>
    {
        var transcriber = new BatchTestTranscriber(failureCount: 1, failure: new InvalidOperationException("job gone"));
        var service = Service(transcriber: transcriber, persistence: new BatchTestPersistence());

        service.BeginFiles([Tmp("upload.m4a")]);
        await WaitUntil(() => !service.IsProcessing);
        Assert.Null(service.Items[0].CloudJobId);
        service.RetryFailed();
        await WaitUntil(() => !service.IsProcessing);

        Assert.Equal([null, null], transcriber.ReceivedResumeJobIds);
    });

    [Fact]
    public void Begin_batch_combines_files_urls_and_existing_library_recordings_in_order() => SingleThreadContext.Run(() =>
    {
        var existingId = Guid.NewGuid();
        var fileId = Guid.NewGuid();
        var remoteId = Guid.NewGuid();
        var source = YouTube("dQw4w9WgXcQ");
        var batchStore = new BatchTestPersistence();
        var service = Service(
            store: new BatchTestRecordingStore(
                duplicate: new BatchTranscriptionDuplicate(fileId, "File", 1),
                remoteDuplicate: new BatchTranscriptionDuplicate(remoteId, "Remote", 1, [Caption("Captions", "en")]),
                matchingRemoteMediaId: source.MediaId),
            extractor: new BatchTestRemoteExtractor(),
            session: Chrome,
            persistence: batchStore);

        service.BeginBatch([Tmp("file.m4a")], [source], "Mixed", string.Empty, [existingId]);

        Assert.Equal([existingId, fileId, remoteId], batchStore.RecordingIds);
        Assert.True(batchStore.DidClose);
        return Task.CompletedTask;
    });

    [Fact]
    public void Append_to_completed_batch_reopens_and_preserves_all_membership() => SingleThreadContext.Run(async () =>
    {
        var existingId = Guid.NewGuid();
        var addedExistingId = Guid.NewGuid();
        var fileId = Guid.NewGuid();
        var remoteId = Guid.NewGuid();
        var source = YouTube("dQw4w9WgXcQ");
        var batchStore = new BatchTestPersistence();
        var service = Service(
            store: new BatchTestRecordingStore(
                duplicate: new BatchTranscriptionDuplicate(fileId, "File", 1),
                remoteDuplicate: new BatchTranscriptionDuplicate(remoteId, "Remote", 1, []),
                matchingRemoteMediaId: source.MediaId),
            extractor: new BatchTestRemoteExtractor(),
            session: Chrome,
            persistence: batchStore);
        var batch = Batch("Research", isProcessingClosed: true, recordingIds: [existingId]);

        var accepted = service.Append(batch, new BatchSources([Tmp("file.m4a")], [source], [addedExistingId]));

        Assert.True(accepted);
        await WaitUntil(() => batchStore.DidClose);
        Assert.True(batchStore.DidReopen);
        Assert.Equal(0, batchStore.CreateCount);
        Assert.Equal([existingId, addedExistingId, fileId, remoteId], batchStore.RecordingIds);
    });

    [Fact]
    public void Append_remote_source_requires_rights_before_reopening_batch() => SingleThreadContext.Run(() =>
    {
        var batchStore = new BatchTestPersistence();
        var service = Service(extractor: new BatchTestRemoteExtractor(), session: Chrome, authorized: () => false, persistence: batchStore);

        var accepted = service.Append(Batch("Research", isProcessingClosed: true), new BatchSources([], [YouTube("dQw4w9WgXcQ")], []));

        Assert.False(accepted);
        Assert.False(batchStore.DidReopen);
        Assert.Equal("Confirm that you own this content or have permission to transcribe it.", service.BatchError);
        return Task.CompletedTask;
    });

    [Fact]
    public void Resume_persisted_batch_reuses_prepared_recording_checkpoint() => SingleThreadContext.Run(async () =>
    {
        var recordingId = Guid.NewGuid();
        var item = BatchItems.ForRemote(YouTube("dQw4w9WgXcQ")) with
        {
            RecordingId = recordingId,
            Status = BatchItemStatus.Failed,
            ErrorMessage = "Offline",
        };
        var batch = Batch("Retry", isProcessingClosed: true, recordingIds: [recordingId], workItems: [item]);
        var preparer = new BatchTestPreparer();
        var batchStore = new BatchTestPersistence();
        var service = Service(
            preparer: preparer,
            store: new BatchTestRecordingStore(existingRecordingId: recordingId, audioFilePath: Tmp("saved.m4a")),
            extractor: new BatchTestRemoteExtractor(),
            session: Chrome,
            persistence: batchStore);

        service.Resume(batch);
        await WaitUntil(() => !service.IsProcessing);

        Assert.Empty(preparer.PreparedSourceNames);
        Assert.Equal(BatchItemStatus.Completed, service.Items[0].Status);
        Assert.True(batchStore.DidReopen);
        Assert.True(batchStore.DidClose);
    });

    [Fact]
    public void Resume_persisted_batch_retries_only_selected_item() => SingleThreadContext.Run(async () =>
    {
        var first = BatchItems.ForFile(Tmp("first.m4a")) with { Status = BatchItemStatus.Failed };
        var second = BatchItems.ForFile(Tmp("second.m4a")) with { Status = BatchItemStatus.Failed };
        var batch = Batch("Retry one", isProcessingClosed: true, workItems: [first, second]);
        var transcriber = new BatchTestTranscriber(waitsForRelease: true);
        var service = Service(transcriber: transcriber, persistence: new BatchTestPersistence());

        service.Resume(batch, new HashSet<Guid> { first.Id });
        await WaitUntil(() => transcriber.TranscribedFileNames.SequenceEqual(["first.m4a"]));

        Assert.Equal(batch.Id, service.ActiveBatchId);
        Assert.Equal([BatchItemStatus.Uploading, BatchItemStatus.Failed], Statuses(service));
        transcriber.ReleaseAll();
        await WaitUntil(() => !service.IsProcessing);
    });

    /// <summary>A refused batch is no longer created, so the open batch here is one that is still running.</summary>
    [Fact]
    public void Resume_does_not_replace_another_open_persistent_batch() => SingleThreadContext.Run(async () =>
    {
        var transcriber = new BatchTestTranscriber(waitsForRelease: true);
        var service = Service(transcriber: transcriber, persistence: new BatchTestPersistence());
        service.BeginBatch([Tmp("first.m4a")], [], "First", string.Empty, []);
        var item = BatchItems.ForFile(Tmp("second.m4a")) with { Status = BatchItemStatus.Failed };
        var second = Batch("Second", isProcessingClosed: true, workItems: [item]);

        Assert.False(service.CanResume(second));
        service.Resume(second);

        Assert.Equal(["first.m4a"], SourceNames(service));
        await WaitUntil(() => service.Items[0].Status == BatchItemStatus.Uploading);
        transcriber.ReleaseAll();
        await WaitUntil(() => !service.IsProcessing);
    });

    /// <summary>[Win] The Mac writes 8 kHz (6000 frames); Windows engines read 16 kHz, so the selection is 12000 frames.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Resumed_trimmed_batch_transcribes_selected_samples_and_cleans_temporary_audio(bool remote) => SingleThreadContext.Run(async () =>
    {
        var directory = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var audioPath = Path.Combine(directory, "original.wav");
            var samples = Enumerable.Repeat((short)8192, 32000).ToArray();
            File.WriteAllBytes(audioPath, WavSlice.WavFile(samples));
            var originalBytes = File.ReadAllBytes(audioPath);
            var recordingId = Guid.NewGuid();
            var recording = FileRecording(recordingId, status: ProcessingStatus.Failed, transcript: null, duration: 2) with
            {
                AudioFileName = "original.wav",
                TrimRange = new AudioTrimRange { StartSeconds = 0.5, EndSeconds = 1.25 },
            };
            var item = (remote ? BatchItems.ForRemote(YouTube("dQw4w9WgXcQ")) : BatchItems.ForFile(audioPath)) with
            {
                RecordingId = recordingId,
                Status = BatchItemStatus.Failed,
                CloudJobId = "whole-job",
            };
            var batch = Batch("Retry selected audio", isProcessingClosed: true, recordingIds: [recordingId], workItems: [item]);
            var transcriber = new BatchTestTranscriber();
            var service = Service(
                transcriber: transcriber,
                store: new BatchTestRecordingStore(existingRecordingId: recordingId, audioFilePath: audioPath, savedRecording: recording),
                extractor: new BatchTestRemoteExtractor(),
                session: Chrome,
                persistence: new BatchTestPersistence());

            service.Resume(batch);
            await WaitUntil(() => !service.IsProcessing);

            Assert.Equal([null], transcriber.ReceivedResumeJobIds);
            Assert.Equal(12000, transcriber.ReceivedFrameCounts[0]);
            Assert.Equal(0.75, transcriber.ReceivedDurations[0]);
            var sent = transcriber.ReceivedAudioPaths[0];
            Assert.NotEqual(audioPath, sent);
            Assert.False(File.Exists(sent));
            Assert.Equal(originalBytes, File.ReadAllBytes(audioPath));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    });

    [Fact]
    public void Resumed_local_batch_marks_transcript_as_local() => SingleThreadContext.Run(async () =>
    {
        var recordingId = Guid.NewGuid();
        var item = BatchItems.ForFile(Tmp("source.m4a")) with { RecordingId = recordingId, Status = BatchItemStatus.Failed };
        var batch = Batch("Local retry", isProcessingClosed: true, recordingIds: [recordingId], workItems: [item]);
        var store = new BatchTestRecordingStore(existingRecordingId: recordingId, audioFilePath: Tmp("saved.m4a"));
        var service = Service(store: store, persistence: new BatchTestPersistence(), settings: () => LocalTestValue);

        service.Resume(batch);
        await WaitUntil(() => !service.IsProcessing);

        Assert.Equal("local", store.CompletedProvenance?.Provider);
        Assert.Equal("local-whisper:test-model", store.CompletedEngine);
    });

    [Fact]
    public void Remote_duplicate_with_missing_captions_retrieves_only_caption_artifact() => SingleThreadContext.Run(async () =>
    {
        var source = YouTube("dQw4w9WgXcQ");
        var caption = Caption("New captions", "en");
        var extractor = new BatchTestRemoteExtractor(caption: caption);
        var transcriber = new BatchTestTranscriber();
        var store = new BatchTestRecordingStore(
            remoteDuplicate: new BatchTranscriptionDuplicate(Guid.NewGuid(), "Existing transcript", 90),
            matchingRemoteMediaId: source.MediaId);
        var service = Service(transcriber: transcriber, store: store, extractor: extractor, session: Chrome);

        service.BeginRemote([source]);
        await WaitUntil(() => !service.IsProcessing && service.CompletedCount == 1);

        Assert.Empty(transcriber.TranscribedFileNames);
        Assert.Equal(0, extractor.DownloadCallCount);
        Assert.Equal("Existing transcript", service.Items[0].TranscriptionText);
        Assert.Equal([caption], service.Items[0].SourceCaptionArtifacts);
        Assert.Equal([caption], store.UpdatedCaptionArtifacts);
    });

    [Fact]
    public void Caption_only_duplicate_without_stored_audio_is_reacquired() => SingleThreadContext.Run(async () =>
    {
        var source = YouTube("dQw4w9WgXcQ");
        var extractor = new BatchTestRemoteExtractor();
        var store = new BatchTestRecordingStore(
            remoteDuplicate: new BatchTranscriptionDuplicate(Guid.NewGuid(), null, 90, [Caption("Existing captions", "en")]),
            matchingRemoteMediaId: source.MediaId);
        var service = Service(store: store, extractor: extractor, session: Chrome);

        service.BeginRemote([source]);
        await WaitUntil(() => !service.IsProcessing && service.CompletedCount == 1);

        Assert.Equal(1, extractor.DownloadCallCount);
        Assert.NotNull(service.Items[0].TranscriptionText);
    });

    [Fact]
    public void Cloud_batch_processes_up_to_three_files_concurrently_and_completes_once() => SingleThreadContext.Run(async () =>
    {
        var transcriber = new BatchTestTranscriber();
        var completionSoundCount = 0;
        var service = Service(transcriber: transcriber, sound: () => completionSoundCount++);

        service.AddFiles([Tmp("first.mov"), Tmp("second.mp4"), Tmp("third.mp4"), Tmp("fourth.mp4")]);
        service.StartIfNeeded();
        await WaitUntil(() => !service.IsProcessing && service.FinishedCount == 4);

        Assert.All(service.Items, i => Assert.Equal(BatchItemStatus.Completed, i.Status));
        Assert.Equal(3, transcriber.MaximumConcurrentCount);
        Assert.Equal(
            new HashSet<string> { "first.m4a", "second.m4a", "third.m4a", "fourth.m4a" },
            transcriber.TranscribedFileNames.ToHashSet());
        Assert.Equal(1, completionSoundCount);
    });

    [Fact]
    public void Local_batch_processes_one_file_at_a_time() => SingleThreadContext.Run(async () =>
    {
        var transcriber = new BatchTestTranscriber(delayMilliseconds: 80);
        var service = Service(transcriber: transcriber, settings: () => LocalTestValue);

        service.AddFiles([Tmp("first.mov"), Tmp("second.mp4")]);
        service.StartIfNeeded();
        await WaitUntil(() => !service.IsProcessing && service.FinishedCount == 2);

        Assert.Equal(1, transcriber.MaximumConcurrentCount);
    });

    [Fact]
    public void Add_reuses_completed_imported_recording_as_duplicate() => SingleThreadContext.Run(() =>
    {
        var recordingId = Guid.NewGuid();
        var preparer = new BatchTestPreparer();
        var transcriber = new BatchTestTranscriber();
        var sourcePath = Tmp($"already-done-{Guid.NewGuid()}.mov");
        File.WriteAllText(sourcePath, "source video");
        try
        {
            var store = new BatchTestRecordingStore(
                duplicate: new BatchTranscriptionDuplicate(recordingId, "Existing transcript", 125),
                matchingSourceIdentity: BatchItems.Identity(sourcePath));
            var service = Service(preparer: preparer, transcriber: transcriber, store: store);

            service.BeginFiles([sourcePath]);

            Assert.Equal(BatchItemStatus.Duplicate, service.Items[0].Status);
            Assert.Equal(recordingId, service.Items[0].RecordingId);
            Assert.Equal("Existing transcript", service.Items[0].TranscriptionText);
            Assert.Equal(125, service.Items[0].DurationSeconds);
            Assert.Empty(preparer.PreparedSourceNames);
            Assert.Empty(transcriber.TranscribedFileNames);
            Assert.False(service.IsProcessing);
        }
        finally
        {
            File.Delete(sourcePath);
        }

        return Task.CompletedTask;
    });

    [Fact]
    public void Add_does_not_reuse_same_name_with_different_source_size() => SingleThreadContext.Run(() =>
    {
        var root = Path.Combine(Path.GetTempPath(), "DidunyDuplicateTests-" + Guid.NewGuid().ToString("N"));
        var firstPath = Path.Combine(root, "first", "shared.mov");
        var secondPath = Path.Combine(root, "second", "shared.mov");
        Directory.CreateDirectory(Path.GetDirectoryName(firstPath)!);
        Directory.CreateDirectory(Path.GetDirectoryName(secondPath)!);
        File.WriteAllText(firstPath, "first");
        File.WriteAllText(secondPath, "different-size");
        try
        {
            var store = new BatchTestRecordingStore(
                duplicate: new BatchTranscriptionDuplicate(Guid.NewGuid(), "Existing transcript", 125),
                matchingSourceIdentity: BatchItems.Identity(firstPath));
            var service = Service(store: store);

            service.AddFiles([firstPath, secondPath]);

            Assert.Equal([BatchItemStatus.Duplicate, BatchItemStatus.Queued], Statuses(service));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }

        return Task.CompletedTask;
    });

    [Fact]
    public void Failed_file_does_not_stop_remaining_batch() => SingleThreadContext.Run(async () =>
    {
        var service = Service(preparer: new BatchTestPreparer(new HashSet<string> { "broken.mov" }));

        service.AddFiles([Tmp("broken.mov"), Tmp("valid.mov")]);
        service.StartIfNeeded();
        await WaitUntil(() => !service.IsProcessing && service.FinishedCount == 2);

        Assert.Equal(BatchItemStatus.Failed, service.Items[0].Status);
        Assert.Equal(BatchItemStatus.Completed, service.Items[1].Status);
        Assert.Equal(1, service.FailedCount);
        Assert.Equal(1, service.CompletedCount);
    });

    [Fact]
    public void Cancel_all_cancels_current_and_pending_items() => SingleThreadContext.Run(async () =>
    {
        var service = Service(transcriber: new BatchTestTranscriber(delayMilliseconds: 10_000));

        service.AddFiles([Tmp("first.mov"), Tmp("second.mov")]);
        service.StartIfNeeded();
        await WaitUntil(() => service.Items[0].Status == BatchItemStatus.Uploading);
        service.CancelAll();
        await WaitUntil(() => !service.IsProcessing);

        Assert.Equal([BatchItemStatus.Cancelled, BatchItemStatus.Cancelled], Statuses(service));
    });

    [Fact]
    public void Preflight_failure_does_not_start_audio_preparation() => SingleThreadContext.Run(() =>
    {
        var preparer = new BatchTestPreparer();
        var service = Service(preparer: preparer, transcriber: new BatchTestTranscriber(preflightError: "Download a model first."));

        service.AddFiles([Tmp("first.mov")]);
        service.StartIfNeeded();

        Assert.Equal("Download a model first.", service.BatchError);
        Assert.False(service.IsProcessing);
        Assert.Empty(preparer.PreparedSourceNames);
        Assert.Equal(BatchItemStatus.Queued, service.Items[0].Status);
        return Task.CompletedTask;
    });

    [Fact]
    public void Add_while_processing_appends_to_the_running_batch() => SingleThreadContext.Run(async () =>
    {
        var transcriber = new BatchTestTranscriber(waitsForRelease: true);
        var service = Service(transcriber: transcriber);

        service.AddFiles([Tmp("first.mov")]);
        service.StartIfNeeded();
        await WaitUntil(() => service.Items[0].Status == BatchItemStatus.Uploading);
        service.AddFiles([Tmp("second.mov")]);
        service.StartIfNeeded();
        await WaitUntil(() => transcriber.MaximumConcurrentCount == 2);
        transcriber.ReleaseAll();
        await WaitUntil(() => !service.IsProcessing && service.FinishedCount == 2);

        Assert.Equal(new HashSet<string> { "first.m4a", "second.m4a" }, transcriber.TranscribedFileNames.ToHashSet());
        Assert.Equal([BatchItemStatus.Completed, BatchItemStatus.Completed], Statuses(service));
    });

    [Fact]
    public void Add_after_processing_appends_without_clearing_finished_rows() => SingleThreadContext.Run(async () =>
    {
        var completionSoundCount = 0;
        var service = Service(sound: () => completionSoundCount++);

        service.BeginFiles([Tmp("first.mov")]);
        await WaitUntil(() => !service.IsProcessing && service.CompletedCount == 1);
        service.AddFiles([Tmp("second.mov")]);
        service.StartIfNeeded();
        await WaitUntil(() => !service.IsProcessing && service.CompletedCount == 2);

        Assert.Equal(["first.mov", "second.mov"], SourceNames(service));
        Assert.Equal([BatchItemStatus.Completed, BatchItemStatus.Completed], Statuses(service));
        Assert.Equal(1, completionSoundCount);
    });

    [Fact]
    public void Completed_item_removes_temporary_prepared_audio() => SingleThreadContext.Run(async () =>
    {
        var outputDirectory = Path.Combine(Path.GetTempPath(), "DidunyBatchTests-" + Guid.NewGuid().ToString("N"));
        var service = Service(preparer: new BatchTestPreparer(outputDirectory: outputDirectory));

        service.AddFiles([Tmp("first.mov")]);
        service.StartIfNeeded();
        await WaitUntil(() => !service.IsProcessing && service.FinishedCount == 1);

        Assert.False(File.Exists(Path.Combine(outputDirectory, "first.m4a")));
        Directory.Delete(outputDirectory, recursive: true);
    });

    [Fact]
    public void Retry_uses_initial_settings_snapshot_and_plays_sound_only_once() => SingleThreadContext.Run(async () =>
    {
        var snapshot = TestValue;
        var transcriber = new BatchTestTranscriber(failureCount: 1);
        var completionSoundCount = 0;
        var service = Service(transcriber: transcriber, settings: () => snapshot, sound: () => completionSoundCount++);

        service.BeginFiles([Tmp("first.mov")]);
        await WaitUntil(() => !service.IsProcessing && service.FailedCount == 1);
        snapshot = new FileTranscriptionSettingsSnapshot(FileTranscriptionProvider.Local, ["de"], "changed-model");

        service.RetryFailed();
        await WaitUntil(() => !service.IsProcessing && service.CompletedCount == 1);

        Assert.Equal([FileTranscriptionProvider.Cloud, FileTranscriptionProvider.Cloud], transcriber.ReceivedSettings.Select(s => s.Provider));
        Assert.All(transcriber.ReceivedSettings, s => Assert.Empty(s.LanguageHints));
        Assert.Equal(1, completionSoundCount);
    });

    [Fact]
    public void Active_item_exposes_exact_server_progress_without_inventing_aggregate_progress() => SingleThreadContext.Run(async () =>
    {
        var transcriber = new BatchTestTranscriber(
            delayMilliseconds: 500,
            progressUpdates: [new BatchJobProgress(BatchJobStatus.Processing, 0.4)]);
        var service = Service(transcriber: transcriber);

        service.BeginFiles([Tmp("first.mov"), Tmp("second.mov")]);
        await WaitUntil(() => service.Items[0].ProgressFraction == 0.4 && service.IsActive(service.Items[0].Id));

        Assert.Equal(0, service.Progress, 3);
        Assert.NotNull(service.Items[0].StartedAt);
        Assert.Null(service.Items[0].FinishedAt);

        service.CancelAll();
        await WaitUntil(() => !service.IsProcessing);
    });

    [Fact]
    public void Status_without_progress_clears_previous_server_percentage() => SingleThreadContext.Run(async () =>
    {
        var transcriber = new BatchTestTranscriber(
            delayMilliseconds: 500,
            progressUpdates: [new BatchJobProgress(BatchJobStatus.Processing, 0.4), new BatchJobProgress(BatchJobStatus.Finalizing)]);
        var service = Service(transcriber: transcriber);

        service.BeginFiles([Tmp("progress.mov")]);
        await WaitUntil(() => service.Items[0].Status == BatchItemStatus.Finalizing);

        Assert.Null(service.Items[0].ProgressFraction);

        service.CancelAll();
        await WaitUntil(() => !service.IsProcessing);
    });
}
