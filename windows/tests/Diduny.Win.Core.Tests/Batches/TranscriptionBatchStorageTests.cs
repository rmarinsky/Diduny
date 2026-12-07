using System.Text;
using Diduny.Win.Core.Batches;
using Diduny.Win.Core.Library;
using Diduny.Win.Core.Tests.Library;
using static Diduny.Win.Core.Tests.Batches.BatchTestSupport;

namespace Diduny.Win.Core.Tests.Batches;

// Port of: TranscriptionBatchStorageTests (DidunyTests/TranscriptionBatchStorageTests.swift), the storage and model
// cases. The library cases are in BatchLibraryDeletionTests.
public sealed class TranscriptionBatchStorageTests : LibraryTestBase
{
    private string MetadataPath => Path.Combine(Root, TranscriptionBatchStorage.FileName);

    private TranscriptionBatchStorage Store() => new(Paths);

    [Fact]
    public void Recording_group_ungroup_removes_only_the_group_and_undo_restores_it()
    {
        var a = Guid.NewGuid();
        var b = Guid.NewGuid();
        var store = Store();
        var batch = store.Create("Files", "", [a]);
        var group = store.CreateRecordingGroup("Campaign", [a, b, a]);
        Assert.Equal([a, b], group.RecordingIds);
        Assert.True(group.IsRecordingGroup);
        Assert.Throws<BatchStorageException>(() => store.Ungroup(batch.Id)); // Ungroup never touches a batch

        store.Ungroup(group.Id);
        var reloaded = Store();
        Assert.Equal([batch.Id], reloaded.Batches.Select(x => x.Id));
        Assert.Equal([a], reloaded.Batches[0].RecordingIds); // Other batches keep their recordings

        reloaded.RestoreGroup(group);
        Assert.Equal(group.Id, reloaded.Batches[0].Id);
        Assert.Equal([a, b], reloaded.Batches[0].RecordingIds);
    }

    // P9 integration: default names use the app's UI language, not the system culture.
    [Fact]
    public void Default_name_uses_the_ui_language()
    {
        var uk = System.Globalization.CultureInfo.GetCultureInfo("uk-UA");
        var text = new BatchText(key => key == BatchText.DefaultNameKey ? "Пакет — {0}" : null);
        var store = new TranscriptionBatchStorage(Paths, text, uk);
        var created = new DateTimeOffset(2026, 12, 7, 10, 0, 0, TimeSpan.Zero);
        var batch = store.Create(" ", "", [], created);
        Assert.Equal("Пакет — " + created.ToLocalTime().ToString("MMM d, yyyy, HH:mm", uk), batch.Name);

        var english = new TranscriptionBatchStorage(Paths, culture: System.Globalization.CultureInfo.GetCultureInfo("en-US"));
        Assert.Equal("Batch — " + created.ToLocalTime().ToString("MMM d, yyyy, HH:mm", System.Globalization.CultureInfo.GetCultureInfo("en-US")), english.Create("", "", [], created).Name);
        english.Update(batch.Id, "", "");
        Assert.StartsWith("Batch — ", english.Batches.First(x => x.Id == batch.Id).Name, StringComparison.Ordinal);
    }

    [Fact]
    public void Batches_saved_before_groups_decode_as_not_groups()
    {
        const string json = """[{"id":"6F9619FF-8B86-D011-B42D-00C04FC964FF","name":"Old","description":"","createdAt":"2026-01-01T00:00:00Z","isProcessingClosed":false,"recordingIDs":[]}]""";
        var batches = LibraryJson.Deserialize<List<TranscriptionBatch>>(Encoding.UTF8.GetBytes(json))!;
        Assert.Null(batches[0].IsRecordingGroup);
    }

    [Fact]
    public void Store_round_trip_preserves_ordered_membership_and_editable_metadata()
    {
        var first = Guid.NewGuid();
        var second = Guid.NewGuid();
        var store = Store();
        var batch = store.Create("  ", "Initial", [first, second], Epoch1700);
        Assert.StartsWith("Batch — ", batch.Name, StringComparison.Ordinal);
        Assert.Contains("2023", batch.Name, StringComparison.Ordinal);
        store.Update(batch.Id, "Research", "Updated");
        store.Close(batch.Id);

        var persisted = Store().Batches[0];
        Assert.Equal("Research", persisted.Name);
        Assert.Equal("Updated", persisted.Description);
        Assert.Equal(Epoch1700, persisted.CreatedAt);
        Assert.Equal([first, second], persisted.RecordingIds);
        Assert.True(persisted.IsProcessingClosed);
    }

    [Fact]
    public void Store_round_trip_preserves_failed_work_for_restart_retry()
    {
        var item = BatchItems.ForRemote(YouTube("dQw4w9WgXcQ")) with { Status = BatchItemStatus.Failed, ErrorMessage = "Network unavailable" };
        var store = Store();
        var batch = store.Create("Retry", "", []);
        store.ReplaceWorkItems([item], batch.Id);
        store.Close(batch.Id);

        var persisted = Store().Batches[0];
        Assert.Equal(Json(new[] { item }), Json(persisted.WorkItems));
        Assert.Equal(TranscriptionBatchStatus.CompletedWithIssues, persisted.Status([]));
        Assert.Contains("Network unavailable", persisted.Markdown([]), StringComparison.Ordinal);
    }

    [Fact]
    public void Corrupt_metadata_is_preserved_and_blocks_writes_instead_of_crashing()
    {
        File.WriteAllText(MetadataPath, "not-json");

        var store = Store();

        Assert.Empty(store.Batches);
        Assert.NotNull(store.LoadErrorMessage);
        Assert.Throws<BatchStorageException>(() => store.Create("Must not overwrite", "", []));
        Assert.Equal("not-json", File.ReadAllText(MetadataPath));
    }

    [Fact]
    public void Unreadable_existing_metadata_blocks_writes()
    {
        Directory.CreateDirectory(MetadataPath);

        var store = Store();

        Assert.NotNull(store.LoadErrorMessage);
        Assert.Throws<BatchStorageException>(() => store.Create("Must not overwrite", "", []));
        Assert.True(Directory.Exists(MetadataPath));
    }

    [Fact]
    public void Batch_derives_status_search_and_markdown_from_current_recordings()
    {
        var completed = FileRecording(title: "Quarterly planning", transcript: "Revenue grew");
        var failed = FileRecording(title: "Customer call", status: ProcessingStatus.Failed, transcript: null);
        var batch = new TranscriptionBatch
        {
            Id = Guid.NewGuid(),
            Name = "Planning",
            Description = "Board preparation",
            CreatedAt = Epoch1700,
            IsProcessingClosed = true,
            RecordingIds = [completed.Id, failed.Id],
        };
        Recording[] recordings = [completed, failed];

        Assert.Equal(TranscriptionBatchStatus.CompletedWithIssues, batch.Status(recordings));
        Assert.True(batch.Matches("revenue", recordings));
        Assert.True(batch.Matches("customer", recordings));
        var markdown = batch.Markdown(recordings);
        Assert.Contains("# Planning", markdown, StringComparison.Ordinal);
        Assert.Contains("## Quarterly planning", markdown, StringComparison.Ordinal);
        Assert.Contains("Revenue grew", markdown, StringComparison.Ordinal);
        Assert.Contains("## Customer call", markdown, StringComparison.Ordinal);
        Assert.Contains("[Transcript unavailable — Failed]", markdown, StringComparison.Ordinal);
    }

    [Fact]
    public void Retryable_work_items_exclude_completed_and_duplicate_results()
    {
        var failed = BatchItems.ForFile(TempFile("failed.m4a")) with { Status = BatchItemStatus.Failed };
        var completed = BatchItems.ForFile(TempFile("completed.m4a")) with { Status = BatchItemStatus.Completed };
        var duplicate = BatchItems.ForFile(TempFile("duplicate.m4a")) with { Status = BatchItemStatus.Duplicate };
        var batch = new TranscriptionBatch
        {
            Id = Guid.NewGuid(),
            Name = "Retry",
            CreatedAt = Epoch1700,
            IsProcessingClosed = true,
            WorkItems = [failed, completed, duplicate],
        };

        Assert.Equal([failed.Id], batch.RetryableWorkItems().Select(i => i.Id));
    }

    [Fact]
    public void Inspectable_work_items_remain_available_after_batch_closes()
    {
        var completed = BatchItems.ForFile(TempFile("completed.m4a")) with { Status = BatchItemStatus.Completed };
        var batch = new TranscriptionBatch
        {
            Id = Guid.NewGuid(),
            Name = "Completed",
            CreatedAt = Epoch1700,
            IsProcessingClosed = true,
            WorkItems = [completed],
        };

        Assert.Equal([completed], batch.InspectableWorkItems());
    }

    [Fact]
    public void Inspector_status_is_hidden_after_successful_processing()
    {
        Assert.True(BatchItemStatus.Processing.ShowsInBatchInspector());
        Assert.True(BatchItemStatus.Failed.ShowsInBatchInspector());
        Assert.False(BatchItemStatus.Completed.ShowsInBatchInspector());
        Assert.False(BatchItemStatus.Duplicate.ShowsInBatchInspector());
    }

    [Fact]
    public void Markdown_keeps_failed_and_completed_work_item_order()
    {
        var completed = FileRecording(title: "Second", transcript: "Done");
        var failedItem = BatchItems.ForFile(TempFile("first.m4a")) with { Status = BatchItemStatus.Failed, ErrorMessage = "Failed first" };
        var completedItem = BatchItems.ForFile(TempFile("second.m4a")) with { Status = BatchItemStatus.Completed, RecordingId = completed.Id };
        var batch = new TranscriptionBatch
        {
            Id = Guid.NewGuid(),
            Name = "Ordered",
            CreatedAt = Epoch1700,
            IsProcessingClosed = true,
            RecordingIds = [completed.Id],
            WorkItems = [failedItem, completedItem],
        };

        var markdown = batch.Markdown([completed]);
        Assert.True(markdown.IndexOf("first.m4a", StringComparison.Ordinal) < markdown.IndexOf("Second", StringComparison.Ordinal));
        Assert.Contains("Type: File Transcription", markdown, StringComparison.Ordinal);
        Assert.DoesNotContain(TempFile("first.m4a"), markdown, StringComparison.Ordinal);
    }

    [Fact]
    public void Removing_recording_cleans_every_batch_reference()
    {
        var shared = Guid.NewGuid();
        var store = Store();
        store.Create("One", "", [shared]);
        store.Create("Two", "", [Guid.NewGuid(), shared]);

        store.RemoveRecordingReferences(new HashSet<Guid> { shared });

        Assert.All(store.Batches, b => Assert.DoesNotContain(shared, b.RecordingIds));
        Assert.All(Store().Batches, b => Assert.DoesNotContain(shared, b.RecordingIds));
    }

    [Fact]
    public void Delete_returns_all_affected_recording_ids_and_removes_shared_references()
    {
        var shared = Guid.NewGuid();
        var owned = Guid.NewGuid();
        var store = Store();
        var target = store.Create("Target", "", [owned, shared]);
        var other = store.Create("Other", "", [shared]);
        var sharedItem = BatchItems.ForFile(TempFile("shared.m4a")) with { RecordingId = shared };
        store.ReplaceWorkItems([sharedItem], other.Id);

        var affected = store.Delete(target.Id).RecordingIds;

        Assert.Equal(new HashSet<Guid> { owned, shared }, affected);
        Assert.Single(store.Batches);
        Assert.Empty(store.Batches[0].RecordingIds);
        Assert.Empty(store.Batches[0].WorkItems!);
    }

    [Fact]
    public void Batch_search_and_markdown_include_details_source_and_every_transcript_version()
    {
        var source = new RemoteMediaSourceMetadata
        {
            Provider = YouTubeRemoteMediaSource.Provider,
            MediaId = "dQw4w9WgXcQ",
            CanonicalUrl = "https://www.youtube.com/watch?v=dQw4w9WgXcQ",
            Title = "Original YouTube title",
            ChannelName = "Channel",
            Description = "YouTube source notes",
        };
        var recording = FileRecording(status: ProcessingStatus.Translated, transcript: "Texto actual", duration: 65) with
        {
            SourceFileName = null,
            RemoteSource = source,
            Title = "Customer workflow",
            Description = "Research interview",
            TranscriptHistory =
            [
                new TranscriptVersion
                {
                    Id = Guid.NewGuid(), CreatedAt = Epoch1700.AddSeconds(10), Kind = TranscriptVersion.VersionKind.Cloud,
                    Provider = "cloud", SourceLanguageCode = "en", Text = "Original phrase",
                },
                new TranscriptVersion
                {
                    Id = Guid.NewGuid(), CreatedAt = Epoch1700.AddSeconds(20), Kind = TranscriptVersion.VersionKind.Translation,
                    Provider = "cloud", SourceLanguageCode = "en", TargetLanguageCode = "es", Text = "Texto actual",
                },
            ],
        };
        var batch = new TranscriptionBatch
        {
            Id = Guid.NewGuid(),
            Name = "Product research",
            Description = "Onboarding",
            CreatedAt = Epoch1700,
            IsProcessingClosed = true,
            RecordingIds = [recording.Id],
        };

        Assert.True(batch.Matches("Customer workflow", [recording]));
        Assert.True(batch.Matches("Research interview", [recording]));
        Assert.True(batch.Matches("Original phrase", [recording]));
        Assert.True(batch.Matches("YouTube source notes", [recording]));

        var markdown = batch.Markdown([recording]);
        Assert.Contains("# Product research", markdown, StringComparison.Ordinal);
        Assert.Contains("Onboarding", markdown, StringComparison.Ordinal);
        Assert.Contains("## Customer workflow", markdown, StringComparison.Ordinal);
        Assert.Contains("Duration: 1:05", markdown, StringComparison.Ordinal);
        Assert.Contains("Research interview", markdown, StringComparison.Ordinal);
        Assert.Contains(source.CanonicalUrl, markdown, StringComparison.Ordinal);
        Assert.Contains("### Cloud", markdown, StringComparison.Ordinal);
        Assert.Contains("Original phrase", markdown, StringComparison.Ordinal);
        Assert.Contains("### Translation · en → es", markdown, StringComparison.Ordinal);
        Assert.Contains("Texto actual", markdown, StringComparison.Ordinal);
    }

    [Fact]
    public void Failed_batch_metadata_write_rolls_back_in_memory_references()
    {
        var recordingId = Guid.NewGuid();
        var store = Store();
        var checkpoint = Path.Combine(Root, "checkpoint.m4a");
        File.WriteAllText(checkpoint, "checkpoint");
        var item = BatchItems.ForFile(TempFile("source.m4a")) with { RecordingId = recordingId, DownloadedAudioUrl = new Uri(checkpoint) };
        var batch = store.Create("Protected", "", [recordingId]);
        store.ReplaceWorkItems([item], batch.Id);
        File.Delete(MetadataPath);
        Directory.CreateDirectory(MetadataPath);

        Assert.ThrowsAny<Exception>(() => store.RemoveRecordingReferences(new HashSet<Guid> { recordingId }));
        Assert.Equal([recordingId], store.Batches[0].RecordingIds);
        Assert.True(File.Exists(checkpoint));
    }

    [Fact]
    public void Unresolved_recording_deletion_blocks_batch_mutation()
    {
        var store = Store();
        File.WriteAllBytes(Paths.DeleteRecoveryJournalFile, LibraryJson.Serialize(new RecordingDeletionRecovery { Recordings = [], StagedFiles = [] }));

        Assert.Throws<BatchStorageException>(() => store.Create("Blocked", "", []));
        Assert.Empty(store.Batches);
    }

    [Fact]
    public void Batch_deletion_rejects_artifact_outside_diduny_temporary_directory()
    {
        var store = Store();
        var outside = Path.Combine(Path.GetPathRoot(Path.GetFullPath(Root))!, "not-a-diduny-checkpoint");
        var item = BatchItems.ForFile(TempFile("source.m4a")) with { DownloadedAudioUrl = new Uri(outside) };
        var batch = store.Create("Protected", "", []);
        store.ReplaceWorkItems([item], batch.Id);

        Assert.ThrowsAny<UnauthorizedAccessException>(() => store.Delete(batch.Id));
        Assert.Equal([batch.Id], store.Batches.Select(b => b.Id));
    }

    // Windows: spec 14 sections 1.2 and 19.2. A hand-made file in the Mac key names and the Swift enum form reads and
    // writes back byte-identical. OPEN: a Mac-exported transcription_batches.json is still missing as a fixture.
    [Fact]
    public void Hand_made_mac_form_round_trips_byte_identical()
    {
        const string json =
            """[{"id":"6F9619FF-8B86-D011-B42D-00C04FC964FF","name":"Mixed","description":"Files and links","createdAt":"2026-12-03T09:41:07Z","isProcessingClosed":true,"recordingIDs":["0A4E3F7C-1C9D-4C3B-9F8B-2D2F6A1B7E11"],"workItems":[{"id":"11111111-2222-3333-4444-555555555555","sourceURL":"file:///C:/Media/interview%20one.m4a","sourceIdentity":{"fileName":"interview one.m4a","fileSizeBytes":1024},"durationSeconds":12.5,"status":{"completed":{}},"transcriptionText":"Hello","recordingID":"0A4E3F7C-1C9D-4C3B-9F8B-2D2F6A1B7E11","progressFraction":1,"sourceCaptionArtifacts":[],"remoteArtifactWork":{"all":{}},"startedAt":"2026-12-03T09:41:08Z","finishedAt":"2026-12-03T09:42:00Z"},{"id":"66666666-7777-8888-9999-AAAAAAAAAAAA","sourceURL":"https://www.youtube.com/watch?v=dQw4w9WgXcQ","sourceIdentity":{"fileName":"watch"},"remoteSource":{"mediaID":"dQw4w9WgXcQ","canonicalURL":"https://www.youtube.com/watch?v=dQw4w9WgXcQ"},"remoteMetadata":{"source":{"provider":"youtube","mediaID":"dQw4w9WgXcQ","canonicalURL":"https://www.youtube.com/watch?v=dQw4w9WgXcQ","title":"Video","channelName":"Channel"},"durationSeconds":60,"audioFormatID":"140","estimatedAudioBytes":1024,"preferredCaption":{"languageCode":"en","displayName":"English","kind":"authored"}},"durationSeconds":60,"status":{"queued":{}},"sourceCaptionArtifacts":[{"text":"Caps","languageCode":"en","provenance":"youtubeAuthored"}],"captionErrorMessage":"Source captions could not be retrieved.","remoteArtifactWork":{"captionsOnly":{}},"downloadedAudioURL":"file:///C:/Temp/youtube-audio-1/source.m4a","cloudJobID":"job-1","cloudJobTrimRange":{"startSeconds":1,"endSeconds":2}}]},{"id":"ABCDEF01-2345-6789-ABCD-EF0123456789","name":"Group","description":"","createdAt":"2026-12-01T08:00:00Z","isProcessingClosed":true,"recordingIDs":[],"isRecordingGroup":true}]""";
        File.WriteAllText(MetadataPath, json);

        var store = Store();
        Assert.Null(store.LoadErrorMessage);
        var items = store.Batches[0].WorkItems!;
        Assert.Equal(BatchItemStatus.Completed, items[0].Status);
        Assert.Equal(BatchItemStatus.Queued, items[1].Status);
        Assert.Equal(RemoteArtifactWork.CaptionsOnly, items[1].RemoteArtifactWork);
        Assert.Equal("dQw4w9WgXcQ", items[1].RemoteSource!.MediaId);
        Assert.Equal(json, Json(store.Batches));
    }

    [Fact]
    public void Unknown_status_case_loads_as_failed_and_keeps_the_batch()
    {
        const string json =
            """[{"id":"6F9619FF-8B86-D011-B42D-00C04FC964FF","name":"New","description":"","createdAt":"2026-12-03T09:41:07Z","isProcessingClosed":true,"recordingIDs":[],"workItems":[{"id":"11111111-2222-3333-4444-555555555555","sourceURL":"file:///C:/a.m4a","sourceIdentity":{"fileName":"a.m4a"},"status":{"somethingNew":{"detail":1}},"remoteArtifactWork":{"later":{}}}]}]""";
        File.WriteAllText(MetadataPath, json);

        var item = Store().Batches[0].WorkItems![0];

        Assert.Equal(BatchItemStatus.Failed, item.Status);
        Assert.Null(item.ErrorMessage);
        Assert.Equal(RemoteArtifactWork.All, item.RemoteArtifactWork);
        Assert.Empty(item.SourceCaptionArtifacts);
    }
}
