using Diduny.Win.Core.Engines;
using Diduny.Win.Core.Library;
using Diduny.Win.Core.Logging;

namespace Diduny.Win.Core.Batches;

// Port of: FileTranscriptionBatchService (Diduny/Core/Services/FileTranscriptionBatchService.swift, Mac PR #128)
/// <summary>
/// Runs a batch of files and YouTube URLs (spec 14 sections 4 and 6). The Mac class is <c>@MainActor</c>: create and
/// call this one on the UI thread. Its work runs on that thread's <see cref="SynchronizationContext"/>; only the
/// preparer, extractor, engines and library hop off it. Files run one at a time on this PC; YouTube work runs up to
/// three items (two downloads, three metadata checks at once). The batch is saved after every status change.
/// </summary>
public sealed class FileTranscriptionBatchService : IFileTranscriptionBatches, IDisposable
{
    public const int CloudConcurrencyLimit = 3;

    private readonly IImportedMediaPreparer preparer;
    private readonly IFileBatchTranscriber transcriber;
    private readonly IBatchRecordingStore recordingStore;
    private readonly IBatchPersistence? batchPersistence;
    private readonly IRemoteMediaExtractor? remoteExtractor;
    private readonly Func<BrowserSessionChoice?> browserSession;
    private readonly Func<bool> remoteMediaAuthorized;
    private readonly Func<FileTranscriptionSettingsSnapshot> settingsSnapshot;
    private readonly Action playCompletionSound;
    private readonly IBatchAudio audio;
    private readonly Func<IDisposable>? keepAwake;
    private readonly BatchText text;
    private readonly TimeProvider clock;
    private readonly SynchronizationContext? context;

    private readonly SemaphoreSlim remoteAcquisitionPermits = new(2);
    private readonly SemaphoreSlim remoteMetadataPermits = new(3);
    private readonly SemaphoreSlim cloudTranscriptionPermits = new(CloudConcurrencyLimit);
    private readonly SemaphoreSlim localTranscriptionPermits = new(1);

    private readonly List<BatchTranscriptionItem> items = [];
    private readonly HashSet<Guid> activeItemIds = [];
    private Task? processingTask;
    private CancellationTokenSource? processingCancellation;
    private Guid? currentBatchId;
    private List<Guid> initialRecordingIds = [];
    private FileTranscriptionSettingsSnapshot? activeSettingsSnapshot;
    private bool hasPlayedCompletionSound;
    private TaskCompletionSource? schedulerSignal;
    private string? batchError;
    private bool isProcessing;

    /// <param name="browserSession">The selected browser session; null when none is picked.</param>
    /// <param name="playCompletionSound">Plays the completion sound when the setting allows it (the caller checks).</param>
    /// <param name="audio">The engine input of a stored row; default <see cref="WavSelectionAudio"/>.</param>
    /// <param name="keepAwake">Keeps the PC awake while the batch runs (Mac <c>beginActivity</c>).</param>
    public FileTranscriptionBatchService(
        IImportedMediaPreparer preparer,
        IFileBatchTranscriber transcriber,
        IBatchRecordingStore recordingStore,
        Func<FileTranscriptionSettingsSnapshot> settingsSnapshot,
        Action playCompletionSound,
        IRemoteMediaExtractor? remoteExtractor = null,
        Func<BrowserSessionChoice?>? browserSession = null,
        Func<bool>? remoteMediaAuthorized = null,
        IBatchPersistence? batchPersistence = null,
        IBatchAudio? audio = null,
        Func<IDisposable>? keepAwake = null,
        BatchText? text = null,
        TimeProvider? clock = null)
    {
        this.preparer = preparer;
        this.transcriber = transcriber;
        this.recordingStore = recordingStore;
        this.settingsSnapshot = settingsSnapshot;
        this.playCompletionSound = playCompletionSound;
        this.remoteExtractor = remoteExtractor;
        this.browserSession = browserSession ?? (() => null);
        this.remoteMediaAuthorized = remoteMediaAuthorized ?? (() => true);
        this.batchPersistence = batchPersistence;
        this.audio = audio ?? new WavSelectionAudio();
        this.keepAwake = keepAwake;
        this.text = text ?? BatchText.English;
        this.clock = clock ?? TimeProvider.System;
        context = SynchronizationContext.Current;
    }

    public event Action? Changed;

    public IReadOnlyList<BatchTranscriptionItem> Items => [.. items];

    public bool IsProcessing
    {
        get => isProcessing;
        private set
        {
            isProcessing = value;
            Notify();
        }
    }

    public string? BatchError
    {
        get => batchError;
        private set
        {
            batchError = value;
            Notify();
        }
    }

    public Guid? ActiveBatchId => currentBatchId;

    public Guid? LastCreatedBatchId { get; private set; }

    public int FinishedCount => items.Count(i => i.Status.IsTerminal());

    public int CompletedCount => items.Count(i => i.Status is BatchItemStatus.Completed or BatchItemStatus.Duplicate);

    public int DuplicateCount => items.Count(i => i.Status == BatchItemStatus.Duplicate);

    public int FailedCount => items.Count(i => i.Status == BatchItemStatus.Failed);

    public double Progress => items.Count == 0 ? 0 : (double)FinishedCount / items.Count;

    public bool IsActive(Guid itemId) => activeItemIds.Contains(itemId);

    // MARK: Begin, append, resume

    public bool BeginBatch(BatchSources sources, string name, string description, EngineChoice? engine)
    {
        ArgumentNullException.ThrowIfNull(sources);
        var settings = engine is null ? null : FileTranscriptionSettingsSnapshot.Snapshot(engine, settingsSnapshot().LanguageHints);
        return BeginBatch(sources.FilePaths, sources.RemoteSources, name, description, sources.ExistingRecordingIds, settings);
    }

    public bool BeginFiles(IReadOnlyList<string> paths) => BeginBatch(paths, [], string.Empty, string.Empty, []);

    public bool BeginRemote(IReadOnlyList<YouTubeRemoteMediaSource> remoteSources) =>
        BeginBatch([], remoteSources, string.Empty, string.Empty, []);

    /// <param name="settings">The engine picked in the batch window (Mac PR #128); null = the Files engine.</param>
    public bool BeginBatch(
        IReadOnlyList<string> paths,
        IReadOnlyList<YouTubeRemoteMediaSource> remoteSources,
        string name,
        string description,
        IReadOnlyList<Guid> existingRecordingIds,
        FileTranscriptionSettingsSnapshot? settings = null)
    {
        ArgumentNullException.ThrowIfNull(paths);
        ArgumentNullException.ThrowIfNull(remoteSources);
        ArgumentNullException.ThrowIfNull(existingRecordingIds);
        if (IsProcessing)
        {
            return false;
        }

        if (paths.Count == 0 && remoteSources.Count == 0 && existingRecordingIds.Count == 0)
        {
            return false;
        }

        BatchError = null;
        if (remoteSources.Count > 0 && !RemoteSourcesAllowed())
        {
            return false;
        }

        ResetFinishedBatchIfNeeded();
        if (currentBatchId is not null)
        {
            return false;
        }

        // Check the engine before the batch exists: a refused batch would stay open with queued items and block every
        // new batch until the app restarts.
        var snapshot = settings ?? settingsSnapshot();
        if ((paths.Count > 0 || remoteSources.Count > 0) && transcriber.PreflightError(snapshot) is { } error)
        {
            BatchError = error;
            return false;
        }

        if (!CreatePersistentBatch(name, description, existingRecordingIds))
        {
            return false;
        }

        if (settings is not null)
        {
            activeSettingsSnapshot = snapshot;
        }

        AddFiles(paths);
        AddRemoteSources(remoteSources);
        StartIfNeeded();
        FinalizePersistentBatchIfFinished();
        return true;
    }

    public bool Append(TranscriptionBatch batch, BatchSources sources)
    {
        ArgumentNullException.ThrowIfNull(batch);
        ArgumentNullException.ThrowIfNull(sources);
        var paths = sources.FilePaths;
        var remoteSources = sources.RemoteSources;
        var existingRecordingIds = sources.ExistingRecordingIds;
        if (paths.Count == 0 && remoteSources.Count == 0 && existingRecordingIds.Count == 0)
        {
            return false;
        }

        if (remoteSources.Count > 0 && !RemoteSourcesAllowed())
        {
            return false;
        }

        if (currentBatchId is { } current)
        {
            if (current != batch.Id)
            {
                return false;
            }

            try
            {
                batchPersistence?.AddRecordingIds(existingRecordingIds, batch.Id);
            }
            catch (Exception ex) when (IsSaveError(ex))
            {
                BatchError = text.UpdateFailed;
                return false;
            }

            initialRecordingIds.AddRange(existingRecordingIds.Where(id => !initialRecordingIds.Contains(id)).Distinct());
            AddFiles(paths);
            AddRemoteSources(remoteSources);
            StartIfNeeded();
            return true;
        }

        ResetFinishedBatchIfNeeded();
        if (currentBatchId is not null)
        {
            return false;
        }

        try
        {
            batchPersistence?.ReopenBatch(batch.Id);
            batchPersistence?.AddRecordingIds(existingRecordingIds, batch.Id);
        }
        catch (Exception ex) when (IsSaveError(ex))
        {
            BatchError = text.ReopenFailed;
            return false;
        }

        currentBatchId = batch.Id;
        initialRecordingIds = [.. batch.RecordingIds.Concat(existingRecordingIds).Distinct()];
        items.Clear();
        items.AddRange(batch.WorkItems ?? []);
        BatchError = null;
        AddFiles(paths);
        AddRemoteSources(remoteSources);
        StartIfNeeded();
        FinalizePersistentBatchIfFinished();
        return true;
    }

    /// <param name="retrying">The items to retry; null = every retryable item.</param>
    public void Resume(TranscriptionBatch batch, IReadOnlySet<Guid>? retrying = null)
    {
        ArgumentNullException.ThrowIfNull(batch);
        if (!CanResume(batch) || batch.WorkItems is not { } persistedItems)
        {
            return;
        }

        var retryableIds = batch.RetryableWorkItems().Select(i => i.Id).ToHashSet();
        var selectedIds = retrying is null ? retryableIds : retryableIds.Where(retrying.Contains).ToHashSet();
        if (selectedIds.Count == 0)
        {
            return;
        }

        try
        {
            batchPersistence?.ReopenBatch(batch.Id);
        }
        catch (Exception ex) when (IsSaveError(ex))
        {
            BatchError = text.ReopenFailed;
            return;
        }

        currentBatchId = batch.Id;
        initialRecordingIds = [.. batch.RecordingIds];
        items.Clear();
        items.AddRange(persistedItems.Select(item =>
        {
            if (item.Status == BatchItemStatus.AuthorizationPaused)
            {
                item = item with { RemoteMetadata = null };
            }

            return !item.Status.IsTerminal() || item.Status == BatchItemStatus.AuthorizationPaused
                ? item with { Status = BatchItemStatus.Failed }
                : item;
        }));
        Retry(selectedIds);
    }

    public bool CanResume(TranscriptionBatch batch)
    {
        ArgumentNullException.ThrowIfNull(batch);
        return !IsProcessing
            && (currentBatchId is null || currentBatchId == batch.Id)
            && batch.WorkItems is { Count: > 0 };
    }

    // MARK: Adding work

    public void AddFiles(IReadOnlyList<string> paths)
    {
        ArgumentNullException.ThrowIfNull(paths);
        if (batchPersistence is not null && currentBatchId is null)
        {
            BeginFiles(paths);
            return;
        }

        var existing = items.Where(i => i.RemoteSource is null).Select(i => i.SourcePath()).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var added = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var initialCount = items.Count;
        foreach (var path in paths)
        {
            var standardized = Path.GetFullPath(path);
            if (existing.Contains(standardized) || !added.Add(standardized))
            {
                continue;
            }

            var item = BatchItems.ForFile(standardized);
            if (recordingStore.CompletedDuplicate(item.SourceIdentity) is { } duplicate)
            {
                item = item with
                {
                    Status = BatchItemStatus.Duplicate,
                    DurationSeconds = duplicate.DurationSeconds,
                    TranscriptionText = duplicate.TranscriptionText,
                    RecordingId = duplicate.RecordingId,
                };
                items.Add(item);
                PersistRecordingId(duplicate.RecordingId);
                continue;
            }

            items.Add(item);
        }

        if (items.Count > initialCount)
        {
            PersistWorkItems();
            WakeScheduler();
            Notify();
        }
    }

    public void AddRemoteSources(IReadOnlyList<YouTubeRemoteMediaSource> remoteSources)
    {
        ArgumentNullException.ThrowIfNull(remoteSources);
        if (batchPersistence is not null && currentBatchId is null)
        {
            BeginRemote(remoteSources);
            return;
        }

        var existingIds = items.Select(i => i.RemoteSource?.MediaId).OfType<string>().ToHashSet(StringComparer.Ordinal);
        var addedIds = new HashSet<string>(StringComparer.Ordinal);
        var initialCount = items.Count;
        foreach (var source in remoteSources)
        {
            if (existingIds.Contains(source.MediaId) || !addedIds.Add(source.MediaId))
            {
                continue;
            }

            var item = BatchItems.ForRemote(source);
            if (recordingStore.CompletedDuplicate(YouTubeRemoteMediaSource.Provider, source.MediaId) is { } duplicate
                && CanReuse(duplicate))
            {
                items.Add(Apply(duplicate, item));
                PersistRecordingId(duplicate.RecordingId);
                continue;
            }

            items.Add(item);
        }

        if (items.Count > initialCount)
        {
            PersistWorkItems();
            WakeScheduler();
            Notify();
        }
    }

    // MARK: Running

    public void StartIfNeeded()
    {
        if (processingTask is not null || !items.Any(i => i.Status == BatchItemStatus.Queued))
        {
            return;
        }

        var snapshot = activeSettingsSnapshot ?? settingsSnapshot();
        if (items.Any(i => i.Status == BatchItemStatus.Queued && i.RemoteSource is not null))
        {
            if (remoteExtractor is null)
            {
                BatchError = text.Describe(new RemoteMediaException(RemoteMediaFailure.RuntimeUnavailable));
                return;
            }

            if (browserSession() is null)
            {
                BatchError = text.SelectBrowserSession;
                return;
            }
        }

        if (transcriber.PreflightError(snapshot) is { } error)
        {
            BatchError = error;
            return;
        }

        activeSettingsSnapshot = snapshot;
        BatchError = null;
        IsProcessing = true;
        var cancellation = new CancellationTokenSource();
        processingCancellation = cancellation;
        processingTask = ProcessQueuedItemsAsync(snapshot, cancellation);
    }

    public void Retry(IReadOnlySet<Guid> itemIds)
    {
        ArgumentNullException.ThrowIfNull(itemIds);
        if (itemIds.Count == 0)
        {
            return;
        }

        for (var index = 0; index < items.Count; index++)
        {
            var item = items[index];
            if (!itemIds.Contains(item.Id)
                || item.Status is not (BatchItemStatus.Failed or BatchItemStatus.PartialResult or BatchItemStatus.Cancelled or BatchItemStatus.AuthorizationPaused))
            {
                continue;
            }

            var isCaptionOnlyRetry = (item.Status == BatchItemStatus.PartialResult || item.RemoteArtifactWork == RemoteArtifactWork.CaptionsOnly)
                && item.TranscriptionText is not null
                && item.CaptionErrorMessage is not null;
            if (item.Status == BatchItemStatus.AuthorizationPaused)
            {
                item = item with { RemoteMetadata = null };
            }

            item = item with
            {
                Status = BatchItemStatus.Queued,
                ErrorMessage = null,
                ProgressFraction = null,
                DownloadedBytes = null,
                TotalDownloadBytes = null,
                StartedAt = null,
                FinishedAt = null,
            };
            items[index] = isCaptionOnlyRetry
                ? item with { RemoteArtifactWork = RemoteArtifactWork.CaptionsOnly }
                : item with { TranscriptionText = null };
        }

        Notify();
        StartIfNeeded();
    }

    public void RetryFailed() => Retry(items
        .Where(i => i.Status is BatchItemStatus.Failed or BatchItemStatus.PartialResult)
        .Select(i => i.Id)
        .ToHashSet());

    public void RetryAuthorization()
    {
        for (var index = 0; index < items.Count; index++)
        {
            var item = items[index];
            if (item.Status != BatchItemStatus.AuthorizationPaused)
            {
                continue;
            }

            items[index] = item with
            {
                Status = BatchItemStatus.Queued,
                RemoteMetadata = item.RemoteSource is null ? item.RemoteMetadata : null,
                ErrorMessage = null,
                FinishedAt = null,
            };
        }

        BatchError = null;
        StartIfNeeded();
    }

    public void CancelAll()
    {
        var now = clock.GetUtcNow();
        for (var index = 0; index < items.Count; index++)
        {
            if (!items[index].Status.IsTerminal())
            {
                items[index] = items[index] with { Status = BatchItemStatus.Cancelled, FinishedAt = now };
            }
        }

        Notify();
        processingCancellation?.Cancel();
        WakeScheduler();
    }

    public void Dispose()
    {
        processingCancellation?.Cancel();
        remoteAcquisitionPermits.Dispose();
        remoteMetadataPermits.Dispose();
        cloudTranscriptionPermits.Dispose();
        localTranscriptionPermits.Dispose();
    }

    private bool RemoteSourcesAllowed()
    {
        if (!remoteMediaAuthorized())
        {
            BatchError = text.RightsRequired;
            return false;
        }

        if (browserSession() is null)
        {
            BatchError = text.SelectBrowserSession;
            return false;
        }

        return true;
    }

    private void ResetFinishedBatchIfNeeded()
    {
        if (!IsProcessing && items.All(i => i.Status.IsTerminal()))
        {
            items.Clear();
            activeSettingsSnapshot = null;
            hasPlayedCompletionSound = false;
            currentBatchId = null;
            initialRecordingIds = [];
            Notify();
        }
    }

    private bool CreatePersistentBatch(string name, string description, IReadOnlyList<Guid> existingRecordingIds)
    {
        initialRecordingIds = [.. existingRecordingIds];
        if (batchPersistence is null)
        {
            return true;
        }

        try
        {
            var batchId = batchPersistence.CreateBatch(name, description, existingRecordingIds);
            currentBatchId = batchId;
            LastCreatedBatchId = batchId;
            return true;
        }
        catch (Exception ex) when (IsSaveError(ex))
        {
            BatchError = text.CreateFailed;
            return false;
        }
    }

    private void PersistRecordingId(Guid recordingId)
    {
        if (batchPersistence is null || currentBatchId is not { } batchId)
        {
            return;
        }

        try
        {
            batchPersistence.AddRecordingIds([recordingId], batchId);
            batchPersistence.ReplaceWorkItems([.. items], batchId);
        }
        catch (Exception ex) when (IsSaveError(ex))
        {
            BatchError = text.SaveFailed;
        }
    }

    private void FinalizePersistentBatchIfFinished()
    {
        if (IsProcessing || !items.All(i => i.Status.IsTerminal()) || batchPersistence is null || currentBatchId is not { } batchId)
        {
            return;
        }

        try
        {
            batchPersistence.ReplaceWorkItems([.. items], batchId);
            batchPersistence.ReplaceRecordingIds([.. initialRecordingIds, .. items.Select(i => i.RecordingId).OfType<Guid>()], batchId);
            batchPersistence.CloseBatch(batchId);
            currentBatchId = null;
            initialRecordingIds = [];
            Notify();
        }
        catch (Exception ex) when (IsSaveError(ex))
        {
            BatchError = text.FinishSaveFailed;
        }
    }

    private async Task ProcessQueuedItemsAsync(FileTranscriptionSettingsSnapshot settings, CancellationTokenSource cancellation)
    {
        // The Mac starts a new Task: the caller finishes first (it stores this task).
        await Task.Yield();
        var cancellationToken = cancellation.Token;
        var activity = keepAwake?.Invoke();
        Log.Transcription.Info($"Batch run started: items={items.Count}");
        try
        {
            if (!await PreflightRemoteAuthorizationAsync(cancellationToken))
            {
                return;
            }

            var hasRemoteWork = items.Any(i => i.RemoteSource is not null && (i.Status == BatchItemStatus.Queued || activeItemIds.Contains(i.Id)));
            var concurrencyLimit = settings.Provider == FileTranscriptionProvider.Cloud ? CloudConcurrencyLimit : hasRemoteWork ? 3 : 1;
            var running = new List<Task>();
            while (!cancellationToken.IsCancellationRequested)
            {
                if (items.Any(i => i.Status == BatchItemStatus.Queued && i.RemoteSource is not null && i.RemoteMetadata is null)
                    && !await PreflightRemoteAuthorizationAsync(cancellationToken))
                {
                    break;
                }

                while (activeItemIds.Count < concurrencyLimit && NextQueuedItemId() is { } itemId)
                {
                    activeItemIds.Add(itemId);
                    running.Add(RunItemAsync(itemId, settings, cancellationToken));
                }

                if (activeItemIds.Count == 0)
                {
                    break;
                }

                await WaitForSchedulerEventAsync();
            }

            // Swift's task group: the children are cancelled with the run and awaited before it ends.
            await Task.WhenAll(running);
        }
        finally
        {
            var wasCancelled = cancellationToken.IsCancellationRequested;
            activity?.Dispose();
            processingTask = null;
            processingCancellation = null;
            cancellation.Dispose();
            activeItemIds.Clear();
            IsProcessing = false;
            var finishedBatch = items.Count > 0 && items.All(i => i.Status.IsTerminal());
            if (!wasCancelled && finishedBatch && !hasPlayedCompletionSound)
            {
                hasPlayedCompletionSound = true;
                playCompletionSound();
            }

            Log.Transcription.Info($"Batch run ended: finished={FinishedCount} failed={FailedCount} cancelled={wasCancelled}");
            if (!wasCancelled && items.Any(i => i.Status == BatchItemStatus.Queued))
            {
                StartIfNeeded();
            }

            FinalizePersistentBatchIfFinished();
        }
    }

    private async Task RunItemAsync(Guid itemId, FileTranscriptionSettingsSnapshot settings, CancellationToken cancellationToken)
    {
        await Task.Yield();
        try
        {
            await ProcessAsync(itemId, settings, cancellationToken);
        }
        finally
        {
            DidFinishProcessing(itemId);
        }
    }

    private sealed record RemotePreflightOutcome(Guid ItemId, RemoteMediaMetadata? Metadata, RemoteMediaException? AuthorizationError, string? FailureMessage);

    private async Task<bool> PreflightRemoteAuthorizationAsync(CancellationToken cancellationToken)
    {
        var candidates = items
            .Where(i => i.Status == BatchItemStatus.Queued && i.RemoteMetadata is null && i.RemoteSource is not null)
            .Select(i => (i.Id, Source: i.RemoteSource!))
            .ToList();
        if (candidates.Count == 0 || remoteExtractor is null || browserSession() is not { } choice)
        {
            return true;
        }

        foreach (var (itemId, _) in candidates)
        {
            Update(itemId, i => i with { Status = BatchItemStatus.CheckingLink });
        }

        RemoteMediaException? authorizationError = null;
        var checks = candidates.Select(c => CheckMetadataAsync(remoteExtractor, c.Id, c.Source, choice.Session, cancellationToken)).ToList();
        await foreach (var finished in Task.WhenEach(checks))
        {
            var outcome = await finished;
            if (cancellationToken.IsCancellationRequested)
            {
                continue;
            }

            if (outcome.Metadata is { } metadata)
            {
                try
                {
                    ImportedMediaLimits.Validate(metadata.DurationSeconds);
                    Update(outcome.ItemId, i => i with { RemoteMetadata = metadata, DurationSeconds = metadata.DurationSeconds, Status = BatchItemStatus.Queued });
                }
                catch (MediaPreparationException ex)
                {
                    var message = text.Describe(ex);
                    Update(outcome.ItemId, i => i with { Status = BatchItemStatus.Failed, ErrorMessage = message, FinishedAt = clock.GetUtcNow() });
                }
            }
            else if (outcome.AuthorizationError is { } error)
            {
                authorizationError ??= error;
                var message = text.Describe(error);
                Update(outcome.ItemId, i => i with { ErrorMessage = message });
            }
            else
            {
                Update(outcome.ItemId, i => i with { Status = BatchItemStatus.Failed, ErrorMessage = outcome.FailureMessage, FinishedAt = clock.GetUtcNow() });
            }
        }

        if (cancellationToken.IsCancellationRequested)
        {
            return false;
        }

        if (authorizationError is not null)
        {
            PauseForAuthorization(authorizationError);
            return false;
        }

        return true;
    }

    private async Task<RemotePreflightOutcome> CheckMetadataAsync(
        IRemoteMediaExtractor extractor, Guid itemId, YouTubeRemoteMediaSource source, BrowserSession? session, CancellationToken cancellationToken)
    {
        try
        {
            await remoteMetadataPermits.WaitAsync(cancellationToken);
        }
        catch (OperationCanceledException ex)
        {
            return new(itemId, null, null, text.Describe(ex));
        }

        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            var metadata = await extractor.MetadataAsync(source, session, cancellationToken);
            return new(itemId, metadata, null, null);
        }
        catch (RemoteMediaException ex) when (ex.RequiresBrowserRecovery)
        {
            return new(itemId, null, ex, null);
        }
        catch (Exception ex)
        {
            return new(itemId, null, null, text.Describe(ex));
        }
        finally
        {
            remoteMetadataPermits.Release();
        }
    }

    private void DidFinishProcessing(Guid itemId)
    {
        activeItemIds.Remove(itemId);
        Notify();
        WakeScheduler();
    }

    private Task WaitForSchedulerEventAsync()
    {
        var signal = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        schedulerSignal = signal;
        return signal.Task;
    }

    private void WakeScheduler()
    {
        var signal = schedulerSignal;
        schedulerSignal = null;
        signal?.TrySetResult();
    }

    private Guid? NextQueuedItemId() =>
        items.FirstOrDefault(i => i.Status == BatchItemStatus.Queued && !activeItemIds.Contains(i.Id))?.Id;

    private Task ProcessAsync(Guid itemId, FileTranscriptionSettingsSnapshot settings, CancellationToken cancellationToken)
    {
        if (Item(itemId) is not { } item)
        {
            return Task.CompletedTask;
        }

        return item.RemoteSource is not null
            ? ProcessRemoteAsync(itemId, settings, cancellationToken)
            : ProcessLocalAsync(itemId, settings, cancellationToken);
    }

    private async Task ProcessRemoteAsync(Guid itemId, FileTranscriptionSettingsSnapshot settings, CancellationToken cancellationToken)
    {
        if (Item(itemId) is not { RemoteSource: { } source } initial || remoteExtractor is not { } extractor || browserSession() is not { } choice)
        {
            return;
        }

        var session = choice.Session;
        var recordingId = initial.RecordingId;
        RemoteDownloadedAudio? downloadedAudio = null;
        PreparedAudio? temporaryAudio = null;
        string? selectedAudioPath = null;
        var captionAttemptFailed = false;
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            MarkStarted(itemId);

            var metadata = Item(itemId)?.RemoteMetadata;
            var storedAudioPath = recordingId is { } stored ? recordingStore.AudioFilePath(stored) : null;

            if (Item(itemId)?.RemoteArtifactWork == RemoteArtifactWork.CaptionsOnly && metadata is not null)
            {
                Update(itemId, i => i with { Status = BatchItemStatus.RetrievingCaptions });
                try
                {
                    var artifact = await WithRemoteAcquisitionPermitAsync(
                        () => extractor.RetrieveCaptionAsync(source, metadata, session, cancellationToken), cancellationToken);
                    IReadOnlyList<TranscriptArtifact> artifacts = artifact is null ? [] : [artifact];
                    if (recordingId is { } id)
                    {
                        await recordingStore.UpdateSourceCaptionArtifactsAsync(id, artifacts);
                    }

                    Update(itemId, i => i with
                    {
                        SourceCaptionArtifacts = artifacts,
                        CaptionErrorMessage = null,
                        ErrorMessage = null,
                        ProgressFraction = 1,
                        Status = BatchItemStatus.Completed,
                        RemoteArtifactWork = RemoteArtifactWork.All,
                        FinishedAt = clock.GetUtcNow(),
                    });
                    return;
                }
                catch (Exception ex) when (ex is not OperationCanceledException && !(ex is RemoteMediaException { RequiresBrowserRecovery: true }))
                {
                    // [Win] The Mac also turns a cancellation here into a partial result; Windows keeps it cancelled.
                    Update(itemId, i => i with
                    {
                        Status = BatchItemStatus.PartialResult,
                        CaptionErrorMessage = BatchText.English.CaptionsUnavailable,
                        ErrorMessage = text.CaptionsUnavailable,
                        FinishedAt = clock.GetUtcNow(),
                    });
                    return;
                }
            }

            if (storedAudioPath is null)
            {
                if (metadata is null)
                {
                    Update(itemId, i => i with { Status = BatchItemStatus.CheckingLink });
                    metadata = await extractor.MetadataAsync(source, session, cancellationToken);
                }

                ImportedMediaLimits.Validate(metadata.DurationSeconds);
                var checkedMetadata = metadata;
                Update(itemId, i => i with { RemoteMetadata = checkedMetadata, DurationSeconds = checkedMetadata.DurationSeconds, Status = BatchItemStatus.CheckingDuplicate });

                if (recordingStore.CompletedDuplicate(metadata.Source, metadata.DurationSeconds) is { } duplicate && CanReuse(duplicate))
                {
                    Update(itemId, i => Apply(duplicate, i));
                    PersistRecordingId(duplicate.RecordingId);
                    return;
                }

                if (Item(itemId)?.DownloadedAudioUrl is { } checkpoint
                    && TranscriptionBatchStorage.ArtifactPath(checkpoint) is var checkpointPath
                    && File.Exists(checkpointPath))
                {
                    downloadedAudio = new RemoteDownloadedAudio(checkpointPath, Path.GetDirectoryName(checkpointPath) ?? string.Empty);
                }
                else
                {
                    var acquisition = await WithRemoteAcquisitionPermitAsync(
                        async () =>
                        {
                            if (Item(itemId) is { } current && current.RemoteArtifactWork != RemoteArtifactWork.TranscriptOnly && current.SourceCaptionArtifacts.Count == 0)
                            {
                                Update(itemId, i => i with { Status = BatchItemStatus.RetrievingCaptions });
                                try
                                {
                                    if (await extractor.RetrieveCaptionAsync(source, checkedMetadata, session, cancellationToken) is { } caption)
                                    {
                                        Update(itemId, i => i with { SourceCaptionArtifacts = [caption] });
                                    }
                                }
                                catch (Exception ex) when (ex is not OperationCanceledException && !(ex is RemoteMediaException { RequiresBrowserRecovery: true }))
                                {
                                    captionAttemptFailed = true;
                                    Update(itemId, i => i with { CaptionErrorMessage = BatchText.English.CaptionsUnavailable });
                                }
                            }

                            Update(itemId, i => i with { Status = BatchItemStatus.Downloading, ProgressFraction = null });
                            var progress = new Progress<RemoteDownloadProgress>(p => Update(itemId, i => i with
                            {
                                DownloadedBytes = p.DownloadedBytes,
                                TotalDownloadBytes = p.TotalBytes,
                                ProgressFraction = p.TotalBytes is > 0 and var total ? Math.Clamp((double)p.DownloadedBytes / total, 0, 1) : null,
                            }));
                            return await extractor.DownloadAudioAsync(source, checkedMetadata, session, progress, cancellationToken);
                        },
                        cancellationToken);
                    downloadedAudio = acquisition;
                    Update(itemId, i => i with { DownloadedAudioUrl = new Uri(Path.GetFullPath(acquisition.FilePath)), Status = BatchItemStatus.Preparing });
                }

                cancellationToken.ThrowIfCancellationRequested();
                Update(itemId, i => i with { Status = BatchItemStatus.Preparing, ProgressFraction = null });
                var prepared = await preparer.PrepareAsync(downloadedAudio.FilePath, cancellationToken);
                temporaryAudio = prepared;
                cancellationToken.ThrowIfCancellationRequested();

                recordingId = await recordingStore.SavePreparedAudioAsync(
                    prepared.WavPath, prepared.DurationSeconds, metadata.Source, Item(itemId)?.SourceCaptionArtifacts ?? []);
                if (recordingId is { } saved)
                {
                    Update(itemId, i => i with { RecordingId = saved });
                    PersistRecordingId(saved);
                    await recordingStore.MarkProcessingAsync(saved);
                }
            }
            else if (recordingId is { } existing)
            {
                await recordingStore.MarkProcessingAsync(existing);
            }

            var originalAudioPath = (recordingId is { } rowId ? recordingStore.AudioFilePath(rowId) : null)
                ?? temporaryAudio?.WavPath
                ?? storedAudioPath
                ?? throw new FileNotFoundException();
            var audioPath = await PrepareSelectedAudioAsync(originalAudioPath, recordingId, itemId, cancellationToken);
            if (audioPath != originalAudioPath)
            {
                selectedAudioPath = audioPath;
            }

            Update(itemId, i => i with
            {
                Status = settings.Provider == FileTranscriptionProvider.Cloud ? BatchItemStatus.Uploading : BatchItemStatus.Processing,
                ProgressFraction = null,
            });
            var transcript = await TranscribeWithPermitAsync(audioPath, settings, itemId, cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();

            if (recordingId is { } completed)
            {
                await recordingStore.MarkCompletedAsync(
                    completed, transcript, new GeneratedTranscriptProvenance { Provider = settings.ProviderRawValue }, settings.EngineLabel);
            }

            Update(itemId, i => i with
            {
                Status = captionAttemptFailed ? BatchItemStatus.PartialResult : BatchItemStatus.Completed,
                ProgressFraction = 1,
                FinishedAt = clock.GetUtcNow(),
                TranscriptionText = transcript.Text,
                ErrorMessage = captionAttemptFailed ? i.CaptionErrorMessage : null,
            });
        }
        catch (RemoteMediaException ex) when (ex.RequiresBrowserRecovery)
        {
            var message = text.Describe(ex);
            Update(itemId, i => i with { ErrorMessage = message });
            PauseForAuthorization(ex);
        }
        catch (OperationCanceledException)
        {
            if (Item(itemId)?.Status == BatchItemStatus.AuthorizationPaused)
            {
                return;
            }

            if (recordingId is { } id)
            {
                await recordingStore.MarkUnprocessedAsync(id);
            }

            Update(itemId, i => i with { Status = BatchItemStatus.Cancelled, FinishedAt = clock.GetUtcNow(), ErrorMessage = null });
        }
        catch (Exception ex)
        {
            Log.Transcription.Error($"Batch item failed: {Log.Error(ex)}");
            var message = text.Describe(ex);
            if (recordingId is { } id)
            {
                await recordingStore.MarkFailedAsync(id, message);
            }

            Update(itemId, i => i with
            {
                Status = i.SourceCaptionArtifacts.Count == 0 ? BatchItemStatus.Failed : BatchItemStatus.PartialResult,
                FinishedAt = clock.GetUtcNow(),
                ErrorMessage = message,
            });
        }
        finally
        {
            if (recordingId is not null)
            {
                if (downloadedAudio is not null)
                {
                    RemoveTemporaryFiles(downloadedAudio);
                }

                Update(itemId, i => i with { DownloadedAudioUrl = null });
                PersistWorkItems();
            }

            RemoveFile(temporaryAudio?.WavPath);
            RemoveFile(selectedAudioPath);
        }
    }

    private async Task ProcessLocalAsync(Guid itemId, FileTranscriptionSettingsSnapshot settings, CancellationToken cancellationToken)
    {
        if (Item(itemId) is not { } initial)
        {
            return;
        }

        var recordingId = initial.RecordingId;
        string? originalAudioPath = null;
        PreparedAudio? temporaryAudio = null;
        string? selectedAudioPath = null;
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            MarkStarted(itemId);

            var storedAudioPath = recordingId is { } stored ? recordingStore.AudioFilePath(stored) : null;
            if (recordingId is { } existing && storedAudioPath is not null)
            {
                originalAudioPath = storedAudioPath;
                await recordingStore.MarkProcessingAsync(existing);
            }
            else
            {
                Update(itemId, i => i with { Status = BatchItemStatus.Preparing });
                var prepared = await preparer.PrepareAsync(initial.SourcePath(), cancellationToken);
                temporaryAudio = prepared;
                cancellationToken.ThrowIfCancellationRequested();

                originalAudioPath = prepared.WavPath;
                Update(itemId, i => i with { DurationSeconds = prepared.DurationSeconds });
                recordingId = await recordingStore.SavePreparedAudioAsync(prepared.WavPath, prepared.DurationSeconds, initial.SourceIdentity);
                if (recordingId is { } saved)
                {
                    Update(itemId, i => i with { RecordingId = saved });
                    PersistRecordingId(saved);
                    await recordingStore.MarkProcessingAsync(saved);
                }
            }

            var audioPath = await PrepareSelectedAudioAsync(originalAudioPath, recordingId, itemId, cancellationToken);
            if (audioPath != originalAudioPath)
            {
                selectedAudioPath = audioPath;
            }

            Update(itemId, i => i with { Status = settings.Provider == FileTranscriptionProvider.Cloud ? BatchItemStatus.Uploading : BatchItemStatus.Processing });
            var transcript = await TranscribeWithPermitAsync(audioPath, settings, itemId, cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();

            if (recordingId is { } completed)
            {
                await recordingStore.MarkCompletedAsync(
                    completed, transcript, new GeneratedTranscriptProvenance { Provider = settings.ProviderRawValue }, settings.EngineLabel);
            }

            Update(itemId, i => i with
            {
                Status = BatchItemStatus.Completed,
                ProgressFraction = 1,
                FinishedAt = clock.GetUtcNow(),
                TranscriptionText = transcript.Text,
                ErrorMessage = null,
            });
        }
        catch (OperationCanceledException)
        {
            if (recordingId is { } id)
            {
                await recordingStore.MarkUnprocessedAsync(id);
            }

            Update(itemId, i => i with { Status = BatchItemStatus.Cancelled, FinishedAt = clock.GetUtcNow(), ErrorMessage = null });
        }
        catch (Exception ex)
        {
            Log.Transcription.Error($"Batch item failed: {Log.Error(ex)}");
            var message = text.Describe(ex);
            if (recordingId is { } id)
            {
                await recordingStore.MarkFailedAsync(id, message);
            }

            Update(itemId, i => i with { Status = BatchItemStatus.Failed, FinishedAt = clock.GetUtcNow(), ErrorMessage = message });
        }
        finally
        {
            RemoveFile(temporaryAudio?.WavPath);
            RemoveFile(selectedAudioPath);
        }
    }

    private void PauseForAuthorization(RemoteMediaException error)
    {
        var message = text.Describe(error);
        BatchError = message;
        for (var index = 0; index < items.Count; index++)
        {
            var item = items[index];
            if (item.RemoteSource is not null && !item.Status.IsTerminal())
            {
                items[index] = item with { Status = BatchItemStatus.AuthorizationPaused, ErrorMessage = item.ErrorMessage ?? message, FinishedAt = null };
            }
        }

        Log.Transcription.Warning($"Batch paused for browser access: {Log.Public(error.Failure)}");
        PersistWorkItems();
        Notify();
        processingCancellation?.Cancel();
        WakeScheduler();
    }

    private async Task<string> PrepareSelectedAudioAsync(string path, Guid? recordingId, Guid itemId, CancellationToken cancellationToken)
    {
        var recording = recordingId is { } id ? recordingStore.StoredRecording(id) : null;
        if (recording is not null)
        {
            Update(itemId, i => i with { DurationSeconds = recording.EffectiveDurationSeconds });
        }

        // [Win] Also without a stored row: a FLAC library file is decoded to the WAV the engines read.
        return await audio.PrepareSelectedAsync(path, recording?.TrimRange, cancellationToken);
    }

    private async Task<BatchTranscript> TranscribeWithPermitAsync(
        string audioPath, FileTranscriptionSettingsSnapshot settings, Guid itemId, CancellationToken cancellationToken)
    {
        var source = Item(itemId)?.DisplayName() ?? Path.GetFileName(audioPath);
        var sourceDurationSeconds = Item(itemId)?.DurationSeconds;
        var permits = settings.Provider == FileTranscriptionProvider.Cloud ? cloudTranscriptionPermits : localTranscriptionPermits;
        await permits.WaitAsync(cancellationToken);
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            var currentRange = Item(itemId)?.RecordingId is { } recordingId ? recordingStore.StoredRecording(recordingId)?.TrimRange : null;
            if (Item(itemId)?.CloudJobTrimRange != currentRange)
            {
                Update(itemId, i => i with { CloudJobId = null, CloudJobTrimRange = null });
                PersistWorkItems();
            }

            return await transcriber.TranscribeAsync(
                audioPath,
                settings,
                source,
                sourceDurationSeconds,
                Item(itemId)?.CloudJobId,
                jobId => OnContext(() =>
                {
                    Update(itemId, i => i with { CloudJobId = jobId, CloudJobTrimRange = currentRange });
                    PersistWorkItems();
                }),
                update => Post(() => Apply(update, itemId)),
                cancellationToken);
        }
        catch (Exception ex)
        {
            // A failed job must not be resumed on retry; a cancelled or interrupted one may still finish.
            if (ex is not OperationCanceledException && !transcriber.JobMayStillFinish(ex) && Item(itemId)?.CloudJobId is not null)
            {
                Update(itemId, i => i with { CloudJobId = null, CloudJobTrimRange = null });
                PersistWorkItems();
            }

            throw;
        }
        finally
        {
            permits.Release();
        }
    }

    private async Task<T> WithRemoteAcquisitionPermitAsync<T>(Func<Task<T>> operation, CancellationToken cancellationToken)
    {
        await remoteAcquisitionPermits.WaitAsync(cancellationToken);
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            return await operation();
        }
        finally
        {
            remoteAcquisitionPermits.Release();
        }
    }

    private BatchTranscriptionItem Apply(BatchTranscriptionDuplicate duplicate, BatchTranscriptionItem item)
    {
        item = item with
        {
            DurationSeconds = duplicate.DurationSeconds,
            TranscriptionText = duplicate.TranscriptionText,
            SourceCaptionArtifacts = duplicate.SourceCaptionArtifacts,
            RecordingId = duplicate.RecordingId,
        };
        var hasTranscript = !string.IsNullOrEmpty(duplicate.TranscriptionText);
        var hasCaptions = duplicate.SourceCaptionArtifacts.Count > 0;
        return hasTranscript && hasCaptions
            ? item with { Status = BatchItemStatus.Duplicate, RemoteArtifactWork = RemoteArtifactWork.All, ProgressFraction = 1, FinishedAt = clock.GetUtcNow() }
            : item with
            {
                Status = BatchItemStatus.Queued,
                RemoteArtifactWork = hasTranscript ? RemoteArtifactWork.CaptionsOnly : RemoteArtifactWork.TranscriptOnly,
                ProgressFraction = null,
                FinishedAt = null,
            };
    }

    private bool CanReuse(BatchTranscriptionDuplicate duplicate) =>
        !string.IsNullOrEmpty(duplicate.TranscriptionText)
        || (duplicate.SourceCaptionArtifacts.Count > 0 && recordingStore.AudioFilePath(duplicate.RecordingId) is not null);

    private BatchTranscriptionItem? Item(Guid itemId) => items.Find(i => i.Id == itemId);

    private void MarkStarted(Guid itemId) =>
        Update(itemId, i => i with { StartedAt = clock.GetUtcNow(), FinishedAt = null, ProgressFraction = null, ErrorMessage = null });

    private void Apply(BatchJobProgress update, Guid itemId) => Update(itemId, item =>
    {
        if (item.Status.IsTerminal())
        {
            return item;
        }

        var status = update.Status switch
        {
            BatchJobStatus.Queued => BatchItemStatus.Queued,
            BatchJobStatus.Uploading => BatchItemStatus.Uploading,
            BatchJobStatus.Processing => BatchItemStatus.Processing,
            BatchJobStatus.Finalizing => BatchItemStatus.Finalizing,
            BatchJobStatus.Error => BatchItemStatus.Failed,
            _ => item.Status,
        };
        return item with { Status = status, ProgressFraction = update.FractionCompleted };
    });

    private void Update(Guid itemId, Func<BatchTranscriptionItem, BatchTranscriptionItem> mutation)
    {
        var index = items.FindIndex(i => i.Id == itemId);
        if (index < 0)
        {
            return;
        }

        var oldStatus = items[index].Status;
        items[index] = mutation(items[index]);
        if (items[index].Status != oldStatus)
        {
            PersistWorkItems();
        }

        Notify();
    }

    private void PersistWorkItems()
    {
        if (batchPersistence is null || currentBatchId is not { } batchId)
        {
            return;
        }

        try
        {
            batchPersistence.ReplaceWorkItems([.. items], batchId);
        }
        catch (Exception ex) when (IsSaveError(ex))
        {
            BatchError = text.SaveFailed;
        }
    }

    private void Notify() => Changed?.Invoke();

    /// <summary>On this service's thread: now when already there, else posted.</summary>
    private void OnContext(Action action)
    {
        if (context is null || SynchronizationContext.Current == context)
        {
            action();
        }
        else
        {
            context.Post(_ => action(), null);
        }
    }

    /// <summary>Always later on this service's thread (the Mac <c>Task { @MainActor in … }</c>).</summary>
    private void Post(Action action)
    {
        if (context is null)
        {
            action();
        }
        else
        {
            context.Post(_ => action(), null);
        }
    }

    private static bool IsSaveError(Exception ex) => ex is BatchStorageException or IOException or UnauthorizedAccessException;

    private static void RemoveTemporaryFiles(RemoteDownloadedAudio downloaded)
    {
        // Only a folder inside the temp root (spec 14 section 1.4), never the root itself.
        if (!TranscriptionBatchStorage.IsValidDownloadedArtifactPath(downloaded.TemporaryDirectory))
        {
            RemoveFile(downloaded.FilePath);
            return;
        }

        try
        {
            if (Directory.Exists(downloaded.TemporaryDirectory))
            {
                Directory.Delete(downloaded.TemporaryDirectory, recursive: true);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Transcription.Warning($"Could not remove downloaded batch audio: {Log.Error(ex)}");
        }
    }

    private static void RemoveFile(string? path)
    {
        if (path is null)
        {
            return;
        }

        try
        {
            File.Delete(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Transcription.Warning($"Could not remove temporary batch audio: {Log.Error(ex)}");
        }
    }
}
