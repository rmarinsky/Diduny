using Diduny.Win.Core.Batches;
using Diduny.Win.Core.Engines;
using Diduny.Win.Core.Library;
using Diduny.Win.Core.Meetings;
using Diduny.Win.Core.Presentation.Batches;

namespace Diduny.Win.Core.Tests.Presentation.Batches;

// P9 integration: the status, display name, search and Markdown cases now run against S1's ports
// (TranscriptionBatchExtensions, BatchItems); the UI rules stay in BatchPresentation.
public sealed class BatchPresentationTests
{
    private static readonly DateTimeOffset Created = new(2026, 12, 7, 10, 0, 0, TimeSpan.Zero);

    private static Recording Row(Guid id, ProcessingStatus status = ProcessingStatus.Transcribed, string? text = "Hello", double duration = 65,
        DateTimeOffset? created = null) => new()
        {
            Id = id,
            CreatedAt = created ?? Created,
            Type = RecordingType.FileTranscription,
            AudioFileName = "a.flac",
            DurationSeconds = duration,
            FileSizeBytes = 1,
            Status = status,
            TranscriptionText = text,
            SourceFileName = "talk.mp3",
        };

    private static BatchTranscriptionItem Item(BatchItemStatus status, Guid? recordingId = null, bool youtube = false, string? error = null) => new()
    {
        Id = Guid.NewGuid(),
        SourceUrl = youtube ? new Uri("https://www.youtube.com/watch?v=abcdefghijk") : new Uri("file:///C:/media/talk%20one.mp3"),
        SourceIdentity = new ImportedMediaIdentity("talk one.mp3", 10),
        RemoteSource = youtube ? new YouTubeRemoteMediaSource("abcdefghijk", new Uri("https://www.youtube.com/watch?v=abcdefghijk")) : null,
        Status = status,
        RecordingId = recordingId,
        ErrorMessage = error,
    };

    private static TranscriptionBatch Batch(IReadOnlyList<Guid> ids, bool closed = true, IReadOnlyList<BatchTranscriptionItem>? items = null) => new()
    {
        Id = Guid.NewGuid(),
        Name = "Batch — Dec 7, 2026, 10:00",
        CreatedAt = Created,
        IsProcessingClosed = closed,
        RecordingIds = ids,
        WorkItems = items,
    };

    private static TranscriptionBatchStatus Status(TranscriptionBatch batch, IReadOnlyList<Recording> rows) => batch.Status(rows);

    [Fact]
    public void Status_follows_the_Mac_rules()
    {
        var a = Guid.NewGuid();
        var b = Guid.NewGuid();
        Assert.Equal(TranscriptionBatchStatus.Processing, Status(Batch([a], closed: false), [Row(a)]));
        Assert.Equal(TranscriptionBatchStatus.Completed, Status(Batch([a, b]), [Row(a), Row(b, ProcessingStatus.Translated)]));
        Assert.Equal(TranscriptionBatchStatus.CompletedWithIssues, Status(Batch([a, b]), [Row(a), Row(b, ProcessingStatus.Failed)]));
        Assert.Equal(TranscriptionBatchStatus.CompletedWithIssues, Status(Batch([a]), []));
        Assert.Equal(TranscriptionBatchStatus.CompletedWithIssues, Status(Batch([a], items: [Item(BatchItemStatus.Failed)]), [Row(a)]));
        Assert.Equal(TranscriptionBatchStatus.Completed, Status(Batch([a], items: [Item(BatchItemStatus.Duplicate, a)]), [Row(a)]));
    }

    [Fact]
    public void Every_item_status_has_a_resource_key_and_the_inspector_hides_completed_and_duplicate()
    {
        foreach (var status in Enum.GetValues<BatchItemStatus>())
        {
            Assert.StartsWith("Batch_Item", BatchPresentation.ItemStatusKey(status), StringComparison.Ordinal);
            Assert.Equal(status is not (BatchItemStatus.Completed or BatchItemStatus.Duplicate), status.ShowsInBatchInspector());
        }
    }

    [Fact]
    public void Tone_retry_recovery_and_spinner()
    {
        Assert.Equal(BatchItemTone.Warning, BatchPresentation.Tone(BatchItemStatus.AuthorizationPaused));
        Assert.Equal(BatchItemTone.Warning, BatchPresentation.Tone(BatchItemStatus.PartialResult));
        Assert.Equal(BatchItemTone.Error, BatchPresentation.Tone(BatchItemStatus.Failed));
        Assert.Equal(BatchItemTone.Secondary, BatchPresentation.Tone(BatchItemStatus.Downloading));

        Assert.True(BatchPresentation.ShowsRetry(Item(BatchItemStatus.Failed)));
        Assert.True(BatchPresentation.ShowsRetry(Item(BatchItemStatus.Cancelled)));
        Assert.False(BatchPresentation.ShowsRetry(Item(BatchItemStatus.Failed, youtube: true)));
        Assert.True(BatchPresentation.ShowsRetry(Item(BatchItemStatus.Cancelled, youtube: true)));
        Assert.True(BatchPresentation.ShowsBrowserRecovery(Item(BatchItemStatus.AuthorizationPaused, youtube: true)));
        Assert.False(BatchPresentation.ShowsBrowserRecovery(Item(BatchItemStatus.AuthorizationPaused)));
        Assert.False(BatchPresentation.ShowsBrowserRecovery(Item(BatchItemStatus.Cancelled, youtube: true)));

        Assert.True(BatchPresentation.ShowsSpinner(true, BatchItemStatus.Queued));
        Assert.False(BatchPresentation.ShowsSpinner(true, BatchItemStatus.Failed));
        Assert.False(BatchPresentation.ShowsSpinner(false, BatchItemStatus.Processing));
        Assert.Equal(43, BatchPresentation.Percent(Item(BatchItemStatus.Processing) with { ProgressFraction = 0.425 }));
        Assert.Null(BatchPresentation.Percent(Item(BatchItemStatus.Failed) with { ProgressFraction = 0.4 }));
    }

    [Fact]
    public void Display_name_is_the_video_title_the_file_name_or_the_url()
    {
        Assert.Equal("talk one.mp3", Item(BatchItemStatus.Queued).DisplayName());
        Assert.Equal("https://www.youtube.com/watch?v=abcdefghijk", Item(BatchItemStatus.Queued, youtube: true).DisplayName());
        var titled = Item(BatchItemStatus.Queued, youtube: true) with
        {
            RemoteMetadata = new RemoteMediaMetadata(
                new RemoteMediaSourceMetadata { Provider = "youtube", MediaId = "abcdefghijk", CanonicalUrl = "https://www.youtube.com/watch?v=abcdefghijk", Title = "Talk" },
                60, "140", null, null),
        };
        Assert.Equal("Talk", titled.DisplayName());
    }

    [Theory]
    [InlineData(0, "", 0, false, false, false, false)]
    [InlineData(2, "", 0, false, false, true, true)]
    [InlineData(2, "", 0, false, false, false, false)]
    [InlineData(0, "", 1, false, false, false, true)]
    [InlineData(0, "https://youtu.be/abcdefghijk", 0, false, true, true, false)]
    [InlineData(0, "https://youtu.be/abcdefghijk", 0, true, false, true, false)]
    [InlineData(0, "https://youtu.be/abcdefghijk", 0, true, true, true, true)]
    [InlineData(0, "  \n ", 1, false, false, false, true)]
    public void Create_needs_a_source_rights_a_session_and_an_engine(int files, string urls, int recordings, bool rights, bool session, bool engine, bool expected) =>
        Assert.Equal(expected, BatchPresentation.CanCreate(files, urls, recordings, rights, session, engine));

    [Fact]
    public void Matches_name_members_and_work_items()
    {
        var a = Guid.NewGuid();
        var batch = Batch([a], items: [Item(BatchItemStatus.Failed, error: "Disk full")]) with { Description = "Quarterly" };
        Recording[] rows = [Row(a, text: "budget review")];
        Assert.True(batch.Matches("", rows, _ => "File"));
        Assert.True(batch.Matches("quarter", rows, _ => "File"));
        Assert.True(batch.Matches("BUDGET", rows, _ => "File"));
        Assert.True(batch.Matches("talk.mp3", rows, _ => "File"));
        Assert.True(batch.Matches("disk", rows, _ => "File"));
        Assert.True(batch.Matches("talk one", rows, _ => "File"));
        Assert.False(batch.Matches("zebra", rows, _ => "File"));
    }

    [Fact]
    public void Markdown_equals_the_Mac_format()
    {
        var a = Guid.NewGuid();
        var b = Guid.NewGuid();
        var rowA = Row(a, duration: 65.4) with
        {
            Description = "Kickoff",
            TranscriptHistory =
            [
                new TranscriptVersion { Id = Guid.NewGuid(), CreatedAt = Created.AddMinutes(5), Kind = TranscriptVersion.VersionKind.Local, Provider = "local", ModelIdentifier = "ggml-base", Text = "Hello" },
                new TranscriptVersion { Id = Guid.NewGuid(), CreatedAt = Created.AddMinutes(6), Kind = TranscriptVersion.VersionKind.Translation, SourceLanguageCode = "en", TargetLanguageCode = "uk", Text = "Привіт" },
            ],
        };
        var rowB = Row(b, ProcessingStatus.Failed, text: null, duration: 3725) with
        {
            RemoteSource = new RemoteMediaSourceMetadata { Provider = "youtube", MediaId = "abcdefghijk", CanonicalUrl = "https://www.youtube.com/watch?v=abcdefghijk", Title = "Talk" },
        };
        var orphan = Item(BatchItemStatus.Failed, error: "Unsupported format");
        var batch = Batch([a, b], items: [Item(BatchItemStatus.Failed, b), orphan]) with { Description = "Notes" };

        var markdown = batch.Markdown([rowA, rowB], _ => "File", s => s.ToString(), r => r.SpecificTitle ?? "File");

        var expected = string.Join("\n\n",
            "# Batch — Dec 7, 2026, 10:00",
            "Notes",
            "Created: 2026-12-07T10:00:00Z",
            "## talk.mp3",
            "Type: File\nDuration: 1:05\nDate: 2026-12-07T10:00:00Z\nDescription: Kickoff",
            "### Local",
            "Processed: 2026-12-07T10:05:00Z\nProvider: local\nModel: ggml-base",
            "Hello",
            "### Translation · en → uk",
            "Processed: 2026-12-07T10:06:00Z",
            "Привіт",
            "## Talk",
            "Type: File\nDuration: 1:02:05\nDate: 2026-12-07T10:00:00Z\nSource URL: https://www.youtube.com/watch?v=abcdefghijk",
            "[Transcript unavailable — Failed]",
            "## talk one.mp3",
            "Type: File Transcription",
            "[Transcript unavailable — Unsupported format]");
        Assert.Equal(expected, markdown);
    }

    [Fact]
    public void Joined_transcripts_skip_rows_without_text()
    {
        var a = Row(Guid.NewGuid(), text: "One", created: Created);
        var b = Row(Guid.NewGuid(), text: null, created: Created.AddMinutes(1));
        var c = Row(Guid.NewGuid(), text: "Three", created: Created.AddMinutes(2));
        Assert.Equal("10:00\nOne\n\n10:02\nThree", BatchPresentation.JoinedTranscripts([a, b, c], t => t.ToString("HH:mm", System.Globalization.CultureInfo.InvariantCulture)));
    }

    [Fact]
    public void List_rows_put_a_group_where_its_first_part_was()
    {
        var newest = Row(Guid.NewGuid(), created: Created.AddHours(3));
        var partTwo = Row(Guid.NewGuid(), created: Created.AddHours(2));
        var loose = Row(Guid.NewGuid(), created: Created.AddHours(1));
        var partOne = Row(Guid.NewGuid(), created: Created);
        var group = Batch([partTwo.Id, partOne.Id]) with { Name = "Standup", IsRecordingGroup = true };
        var notGroup = Batch([loose.Id]);
        Recording[] all = [newest, partTwo, loose, partOne];

        var rows = RecordingsListRows.Rows(all, r => r.Id, r => r.CreatedAt, [group, notGroup], flat: false);
        Assert.Equal(3, rows.Count);
        Assert.Same(newest, rows[0].Recording);
        Assert.Same(loose, rows[1].Recording);
        Assert.Equal(group.Id, rows[2].Group!.Id);
        Assert.Equal([partOne, partTwo], rows[2].Parts);

        var flat = RecordingsListRows.Rows(all, r => r.Id, r => r.CreatedAt, [group], flat: true);
        Assert.Equal(4, flat.Count);
        Assert.Equal("Standup", flat[1].GroupName);
        Assert.Null(flat[2].GroupName);
    }

    [Fact]
    public void Engine_options_and_selection()
    {
        var none = BatchEngineOptions.Options(parakeetReady: false, new HashSet<string>());
        Assert.Empty(none);
        Assert.Null(BatchEngineOptions.Selected(none, null, new JobProviderSelection(MeetingEngineIds.Parakeet)));

        var options = BatchEngineOptions.Options(parakeetReady: true, new HashSet<string> { "ggml-large-v3-turbo", "ggml-base" });
        Assert.Equal(["Parakeet V3", "Base", "Large v3 Turbo"], options.Select(o => o.Name));

        var turbo = new EngineChoice(MeetingEngineIds.Whisper, "ggml-large-v3-turbo");
        Assert.Equal(turbo, BatchEngineOptions.Selected(options, null, new JobProviderSelection(MeetingEngineIds.Whisper, "ggml-large-v3-turbo")));
        Assert.Equal(new EngineChoice(MeetingEngineIds.Parakeet), BatchEngineOptions.Selected(options, null, new JobProviderSelection(MeetingEngineIds.DidunyCloud)));
        Assert.Equal(turbo, BatchEngineOptions.Selected(options, turbo, new JobProviderSelection(MeetingEngineIds.Parakeet)));
        Assert.Equal(new EngineChoice(MeetingEngineIds.Whisper, "ggml-base"),
            BatchEngineOptions.Selected(options, new EngineChoice(MeetingEngineIds.Whisper, "gone"), new JobProviderSelection(MeetingEngineIds.Whisper)));

        Assert.Equal("Large v3 Turbo", BatchEngineOptions.Offer(false, "").Name);
        Assert.Equal("Parakeet V3", BatchEngineOptions.Offer(true, "640 MB").Name);
    }
}
