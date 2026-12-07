using Diduny.Win.Core.Batches;
using Diduny.Win.Core.Engines;
using Diduny.Win.Core.Library;
using Diduny.Win.Core.Logging;
using Diduny.Win.Core.Presentation.Batches;
using Microsoft.UI.Dispatching;

namespace Diduny.Win.Main.Pages.Batches;

/// <summary>
/// P9 S3 fake of <see cref="IFileTranscriptionBatches"/> (spec 14 section 19.4): items walk through the statuses on a
/// timer, nothing is decoded or transcribed and no library row is made. A file whose name contains "broken" fails; a
/// YouTube id that starts with "zz" pauses for authorization. <see cref="ShowEveryStatus"/> fills one batch with an
/// item in each status (the demo). S1's <c>FileTranscriptionBatchService</c> replaces it (pending integration).
/// </summary>
public sealed class ScriptedFileTranscriptionBatches : IFileTranscriptionBatches
{
    private static readonly BatchItemStatus[] FileSteps = [BatchItemStatus.Queued, BatchItemStatus.Preparing, BatchItemStatus.Processing, BatchItemStatus.Completed];

    private static readonly BatchItemStatus[] RemoteSteps =
    [
        BatchItemStatus.Queued, BatchItemStatus.CheckingLink, BatchItemStatus.CheckingDuplicate, BatchItemStatus.RetrievingCaptions,
        BatchItemStatus.Downloading, BatchItemStatus.Preparing, BatchItemStatus.Processing, BatchItemStatus.Completed,
    ];

    private readonly InMemoryBatchLibrary library;
    private readonly DispatcherQueueTimer timer;
    private readonly List<BatchTranscriptionItem> items = [];
    private readonly HashSet<Guid> active = [];
    private IReadOnlyList<Guid> initialIds = [];

    public ScriptedFileTranscriptionBatches(InMemoryBatchLibrary library, DispatcherQueue dispatcher)
    {
        this.library = library;
        timer = dispatcher.CreateTimer();
        timer.Interval = TimeSpan.FromMilliseconds(700);
        timer.Tick += (_, _) => Step();
    }

    public event Action? Changed;

    public IReadOnlyList<BatchTranscriptionItem> Items => items;

    public bool IsProcessing => timer.IsRunning;

    public Guid? ActiveBatchId { get; private set; }

    public Guid? LastCreatedBatchId { get; private set; }

    public string? BatchError { get; private set; }

    public bool IsActive(Guid itemId) => active.Contains(itemId);

    public bool BeginBatch(BatchSources sources, string name, string description, EngineChoice? engine)
    {
        if (sources.FilePaths.Count + sources.RemoteSources.Count + sources.ExistingRecordingIds.Count == 0 || IsProcessing
            || (ActiveBatchId is not null && items.Any(i => !BatchPresentation.IsTerminal(i.Status))))
        {
            return false;
        }

        BatchError = null;
        items.Clear();
        var batch = library.Create(name, description, sources.ExistingRecordingIds);
        ActiveBatchId = LastCreatedBatchId = batch.Id;
        initialIds = sources.ExistingRecordingIds;
        AddWork(sources);
        Log.Ui.Info($"scripted batch begun id={batch.Id} files={sources.FilePaths.Count} urls={sources.RemoteSources.Count} rows={sources.ExistingRecordingIds.Count} engine={Log.Public(engine?.EngineId ?? "none")}");
        Start();
        return true;
    }

    public bool Append(TranscriptionBatch batch, BatchSources sources)
    {
        if (ActiveBatchId is Guid current && current != batch.Id)
        {
            BatchError = null;
            return false;
        }

        if (ActiveBatchId is null)
        {
            ActiveBatchId = batch.Id;
            initialIds = batch.RecordingIds;
            items.Clear();
            items.AddRange(batch.WorkItems ?? []);
            library.Update(batch.Id, b => b with { IsProcessingClosed = false });
        }

        library.Update(batch.Id, b => b with { RecordingIds = [.. b.RecordingIds.Concat(sources.ExistingRecordingIds).Distinct()] });
        initialIds = [.. initialIds.Concat(sources.ExistingRecordingIds).Distinct()];
        AddWork(sources);
        Start();
        return true;
    }

    public bool CanResume(TranscriptionBatch batch) =>
        !IsProcessing && (ActiveBatchId is null || ActiveBatchId == batch.Id) && batch.WorkItems is { Count: > 0 };

    public void Resume(TranscriptionBatch batch, IReadOnlySet<Guid>? retrying = null)
    {
        if (!CanResume(batch))
        {
            return;
        }

        ActiveBatchId = batch.Id;
        initialIds = batch.RecordingIds;
        library.Update(batch.Id, b => b with { IsProcessingClosed = false });
        items.Clear();
        items.AddRange((batch.WorkItems ?? []).Select(i =>
            i.Status == BatchItemStatus.AuthorizationPaused || !BatchPresentation.IsTerminal(i.Status) ? i with { Status = BatchItemStatus.Failed } : i));
        var retryable = items.Where(i => BatchPresentation.ShowsInInspector(i.Status)).Select(i => i.Id);
        Retry((retrying ?? retryable.ToHashSet()).Intersect(retryable).ToHashSet());
    }

    public void Retry(IReadOnlySet<Guid> itemIds)
    {
        for (var i = 0; i < items.Count; i++)
        {
            if (itemIds.Contains(items[i].Id) && items[i].Status is BatchItemStatus.Failed or BatchItemStatus.PartialResult
                or BatchItemStatus.Cancelled or BatchItemStatus.AuthorizationPaused)
            {
                items[i] = items[i] with { Status = BatchItemStatus.Queued, ErrorMessage = null, ProgressFraction = null, StartedAt = null, FinishedAt = null };
            }
        }

        BatchError = null;
        Start();
    }

    public void RetryFailed() =>
        Retry(items.Where(i => i.Status is BatchItemStatus.Failed or BatchItemStatus.PartialResult).Select(i => i.Id).ToHashSet());

    public void RetryAuthorization()
    {
        for (var i = 0; i < items.Count; i++)
        {
            if (items[i].Status == BatchItemStatus.AuthorizationPaused)
            {
                items[i] = items[i] with { Status = BatchItemStatus.Queued, ErrorMessage = null, RemoteSource = items[i].RemoteSource is { } s && s.MediaId.StartsWith("zz", StringComparison.Ordinal) ? s with { MediaId = "ok" + s.MediaId[2..] } : items[i].RemoteSource };
            }
        }

        BatchError = null;
        Start();
    }

    public void CancelAll()
    {
        for (var i = 0; i < items.Count; i++)
        {
            if (!BatchPresentation.IsTerminal(items[i].Status))
            {
                items[i] = items[i] with { Status = BatchItemStatus.Cancelled, FinishedAt = DateTimeOffset.Now, ProgressFraction = null };
            }
        }

        active.Clear();
        timer.Stop();
        FinishIfDone();
        Raise();
    }

    /// <summary>The demo: one open batch with an item in each status, as the inspector shows them.</summary>
    public TranscriptionBatch ShowEveryStatus(IReadOnlyList<Guid> memberIds, string pausedMessage, string failedMessage, string captionMessage)
    {
        var batch = library.Create("Interviews, December", "Every status of the batch inspector (demo data).", memberIds);
        ActiveBatchId = LastCreatedBatchId = batch.Id;
        initialIds = memberIds;
        items.Clear();
        var index = 0;
        foreach (var status in Enum.GetValues<BatchItemStatus>())
        {
            var youtube = status is BatchItemStatus.CheckingLink or BatchItemStatus.CheckingDuplicate or BatchItemStatus.RetrievingCaptions
                or BatchItemStatus.Downloading or BatchItemStatus.AuthorizationPaused or BatchItemStatus.PartialResult;
            var item = NewItem(youtube ? null : $"C:\\Demo\\interview-{++index:00}.m4a", youtube ? new YouTubeRemoteMediaSource($"demoVideo{index++:00}", new Uri($"https://www.youtube.com/watch?v=demoVideo{index:00}")) : null) with
            {
                Status = status,
                ProgressFraction = status is BatchItemStatus.Downloading or BatchItemStatus.Processing or BatchItemStatus.Uploading ? 0.42 : null,
                ErrorMessage = status switch
                {
                    BatchItemStatus.AuthorizationPaused => pausedMessage,
                    BatchItemStatus.Failed => failedMessage,
                    BatchItemStatus.PartialResult => captionMessage,
                    _ => null,
                },
                RecordingId = status == BatchItemStatus.Processing && memberIds.Count > 0 ? memberIds[0] : null,
            };
            items.Add(item);
            if (InWork(status))
            {
                active.Add(item.Id);
            }
        }

        library.Update(batch.Id, b => b with { WorkItems = [.. items] });
        Raise();
        return batch;
    }

    private void AddWork(BatchSources sources)
    {
        var known = items.Select(i => i.SourceUrl).ToHashSet();
        foreach (var path in sources.FilePaths)
        {
            var url = new Uri(Path.GetFullPath(path));
            if (known.Add(url))
            {
                items.Add(NewItem(path, null));
            }
        }

        var media = items.Where(i => i.RemoteSource is not null).Select(i => i.RemoteSource!.MediaId).ToHashSet(StringComparer.Ordinal);
        foreach (var source in sources.RemoteSources.Where(s => media.Add(s.MediaId)))
        {
            items.Add(NewItem(null, source));
        }
    }

    private static BatchTranscriptionItem NewItem(string? path, YouTubeRemoteMediaSource? remote)
    {
        long? size = null;
        if (path is not null)
        {
            try
            {
                size = File.Exists(path) ? new FileInfo(path).Length : null;
            }
            catch (IOException)
            {
            }
        }

        return new BatchTranscriptionItem
        {
            Id = Guid.NewGuid(),
            SourceUrl = remote?.CanonicalUrl ?? new Uri(Path.GetFullPath(path!)),
            SourceIdentity = new ImportedMediaIdentity(remote is null ? Path.GetFileName(path!) : remote.MediaId, size),
            RemoteSource = remote,
            Status = BatchItemStatus.Queued,
        };
    }

    private void Start()
    {
        if (items.Any(i => i.Status == BatchItemStatus.Queued))
        {
            timer.Start();
        }
        else
        {
            FinishIfDone();
        }

        Raise();
    }

    /// <summary>One tick: the first item in work moves one step (one local transcription at a time, as the Mac).</summary>
    private void Step()
    {
        var index = items.FindIndex(i => !BatchPresentation.IsTerminal(i.Status) && i.Status != BatchItemStatus.AuthorizationPaused);
        if (index < 0)
        {
            active.Clear();
            timer.Stop();
            FinishIfDone();
            Raise();
            return;
        }

        var item = items[index];
        active.Clear();
        active.Add(item.Id);
        var steps = item.RemoteSource is null ? FileSteps : RemoteSteps;
        var progressing = item.Status is BatchItemStatus.Downloading or BatchItemStatus.Processing && (item.ProgressFraction ?? 0) < 0.9;
        if (progressing)
        {
            items[index] = item with { ProgressFraction = Math.Round((item.ProgressFraction ?? 0) + 0.3, 2) };
        }
        else if (item.Status == BatchItemStatus.Preparing && item.RemoteSource is null && item.SourceIdentity.FileName.Contains("broken", StringComparison.OrdinalIgnoreCase))
        {
            items[index] = item with { Status = BatchItemStatus.Failed, ErrorMessage = "The file has no audio track.", FinishedAt = DateTimeOffset.Now };
        }
        else if (item.Status == BatchItemStatus.CheckingLink && item.RemoteSource!.MediaId.StartsWith("zz", StringComparison.Ordinal))
        {
            // Port of: pauseForAuthorization: every unfinished YouTube item waits, the run stops.
            BatchError = "YouTube requires sign-in. Open the video in the selected browser profile, sign in, then check access.";
            for (var i = 0; i < items.Count; i++)
            {
                if (items[i].RemoteSource is not null && !BatchPresentation.IsTerminal(items[i].Status))
                {
                    items[i] = items[i] with { Status = BatchItemStatus.AuthorizationPaused, ErrorMessage = BatchError };
                }
            }

            active.Clear();
            timer.Stop();
        }
        else
        {
            var next = steps[Math.Min(Array.IndexOf(steps, item.Status) + 1, steps.Length - 1)];
            items[index] = item with
            {
                Status = next,
                StartedAt = item.StartedAt ?? DateTimeOffset.Now,
                ProgressFraction = next is BatchItemStatus.Downloading or BatchItemStatus.Processing ? 0 : next == BatchItemStatus.Completed ? 1 : null,
                FinishedAt = next == BatchItemStatus.Completed ? DateTimeOffset.Now : null,
            };
        }

        SaveItems();
        Raise();
    }

    private void SaveItems()
    {
        if (ActiveBatchId is Guid id)
        {
            library.Update(id, b => b with { WorkItems = [.. items] });
        }
    }

    /// <summary>Port of: finalizeBatchIfNeeded: all terminal → save, close, clear the current batch.</summary>
    private void FinishIfDone()
    {
        if (ActiveBatchId is not Guid id || items.Any(i => !BatchPresentation.IsTerminal(i.Status)))
        {
            return;
        }

        library.Update(id, b => b with
        {
            WorkItems = [.. items],
            RecordingIds = [.. initialIds.Concat(items.Where(i => i.RecordingId is not null).Select(i => i.RecordingId!.Value)).Distinct()],
            IsProcessingClosed = true,
        });
        ActiveBatchId = null;
    }

    private static bool InWork(BatchItemStatus status) => status is BatchItemStatus.CheckingLink or BatchItemStatus.CheckingDuplicate
        or BatchItemStatus.RetrievingCaptions or BatchItemStatus.Downloading or BatchItemStatus.Preparing or BatchItemStatus.Uploading
        or BatchItemStatus.Processing or BatchItemStatus.Finalizing;

    private void Raise() => Changed?.Invoke();
}
