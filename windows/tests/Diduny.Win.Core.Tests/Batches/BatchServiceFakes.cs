using System.Collections.Concurrent;
using System.Text;
using Diduny.Win.Core.Batches;
using Diduny.Win.Core.Library;
using Xunit;

namespace Diduny.Win.Core.Tests.Batches;

/// <summary>The Mac <c>@MainActor</c> in tests: one thread runs the test body and every continuation it posts.</summary>
internal sealed class SingleThreadContext : SynchronizationContext
{
    private readonly BlockingCollection<(SendOrPostCallback Callback, object? State)> queue = [];

    public static void Run(Func<Task> body)
    {
        var previous = Current;
        var context = new SingleThreadContext();
        SetSynchronizationContext(context);
        try
        {
            var task = body();
            task.ContinueWith(_ => context.queue.CompleteAdding(), TaskScheduler.Default);
            foreach (var (callback, state) in context.queue.GetConsumingEnumerable())
            {
                callback(state);
            }

            task.GetAwaiter().GetResult();
        }
        finally
        {
            SetSynchronizationContext(previous);
        }
    }

    public override void Post(SendOrPostCallback d, object? state)
    {
        try
        {
            queue.Add((d, state));
        }
        catch (InvalidOperationException)
        {
            // The test has ended; late progress posts are dropped.
        }
    }

    public override void Send(SendOrPostCallback d, object? state) => throw new NotSupportedException();

    public override SynchronizationContext CreateCopy() => this;
}

internal static class BatchServiceTestSupport
{
    public static readonly FileTranscriptionSettingsSnapshot TestValue = new(FileTranscriptionProvider.Cloud, [], string.Empty);

    public static readonly FileTranscriptionSettingsSnapshot LocalTestValue = new(FileTranscriptionProvider.Local, [], "test-model");

    public static BrowserSessionChoice Chrome() => new(new BrowserSession(BrowserKind.Chrome, "Default", "Roman"));

    /// <summary>A path like the Mac tests' <c>/tmp/&lt;name&gt;</c>; the file need not exist.</summary>
    public static string Tmp(string name) => BatchTestSupport.TempFile(name);

    public static async Task WaitUntil(Func<bool> condition, int timeoutMilliseconds = 3000)
    {
        var deadline = DateTime.UtcNow.AddMilliseconds(timeoutMilliseconds);
        while (!condition())
        {
            if (DateTime.UtcNow > deadline)
            {
                Assert.Fail("Timed out waiting for batch state");
            }

            await Task.Delay(10);
        }
    }

    public static TranscriptionBatch Batch(
        string name,
        bool isProcessingClosed = false,
        IReadOnlyList<Guid>? recordingIds = null,
        IReadOnlyList<BatchTranscriptionItem>? workItems = null,
        Guid? id = null) => new()
        {
            Id = id ?? Guid.NewGuid(),
            Name = name,
            CreatedAt = DateTimeOffset.UtcNow,
            IsProcessingClosed = isProcessingClosed,
            RecordingIds = recordingIds ?? [],
            WorkItems = workItems,
        };

    public static TranscriptArtifact Caption(string text, string language) =>
        new() { Text = text, LanguageCode = language, Provenance = TranscriptArtifact.ArtifactProvenance.YoutubeAuthored };
}

internal sealed class BatchTestPreparer(IReadOnlySet<string>? failingSourceNames = null, string? outputDirectory = null) : IImportedMediaPreparer
{
    private readonly string outputDirectory = outputDirectory ?? Path.Combine(Path.GetTempPath(), "DidunyBatchTests-" + Guid.NewGuid().ToString("N"));

    public List<string> PreparedSourceNames { get; } = [];

    public Task<PreparedAudio> PrepareAsync(string sourcePath, CancellationToken cancellationToken)
    {
        var name = Path.GetFileName(sourcePath);
        PreparedSourceNames.Add(name);
        if (failingSourceNames?.Contains(name) == true)
        {
            throw new InvalidDataException("preparation failed");
        }

        Directory.CreateDirectory(outputDirectory);
        var output = Path.Combine(outputDirectory, Path.GetFileNameWithoutExtension(sourcePath) + ".m4a");
        File.WriteAllText(output, "test audio");
        return Task.FromResult(new PreparedAudio(output, 12));
    }
}

internal sealed class BatchTestRemoteExtractor(
    int metadataAuthorizationFailureCount = 0,
    int captionAuthorizationFailureCount = 0,
    TranscriptArtifact? caption = null,
    int captionFailureCount = 0,
    int metadataDelayMilliseconds = 0,
    int downloadDelayMilliseconds = 0) : IRemoteMediaExtractor
{
    private int remainingAuthorizationFailures = metadataAuthorizationFailureCount;
    private int remainingCaptionAuthorizationFailures = captionAuthorizationFailureCount;
    private int remainingCaptionFailures = captionFailureCount;
    private int concurrentDownloadCount;

    public int MetadataCallCount { get; private set; }

    public int DownloadCallCount { get; private set; }

    public int MaximumConcurrentDownloadCount { get; private set; }

    public RemoteMediaFailure AuthorizationFailure { get; set; } = RemoteMediaFailure.AuthorizationRequired;

    public List<BrowserSession?> MetadataSessions { get; } = [];

    public async Task<RemoteMediaMetadata> MetadataAsync(YouTubeRemoteMediaSource source, BrowserSession? session, CancellationToken cancellationToken)
    {
        MetadataCallCount++;
        MetadataSessions.Add(session);
        if (metadataDelayMilliseconds > 0)
        {
            await Task.Delay(metadataDelayMilliseconds, cancellationToken);
        }

        if (remainingAuthorizationFailures > 0)
        {
            remainingAuthorizationFailures--;
            throw new RemoteMediaException(AuthorizationFailure);
        }

        return new RemoteMediaMetadata(
            new RemoteMediaSourceMetadata
            {
                Provider = YouTubeRemoteMediaSource.Provider,
                MediaId = source.MediaId,
                CanonicalUrl = source.CanonicalUrl.AbsoluteUri,
                Title = "Video " + source.MediaId,
                ChannelName = "Channel",
            },
            60,
            "audio",
            1024,
            caption is null ? null : new RemoteCaptionTrack(caption.LanguageCode, caption.LanguageCode, RemoteCaptionKind.Authored));
    }

    public Task<TranscriptArtifact?> RetrieveCaptionAsync(
        YouTubeRemoteMediaSource source, RemoteMediaMetadata metadata, BrowserSession? session, CancellationToken cancellationToken)
    {
        if (remainingCaptionAuthorizationFailures > 0)
        {
            remainingCaptionAuthorizationFailures--;
            throw new RemoteMediaException(RemoteMediaFailure.AuthorizationRequired);
        }

        if (remainingCaptionFailures > 0)
        {
            remainingCaptionFailures--;
            throw new InvalidOperationException("caption failed");
        }

        return Task.FromResult(caption);
    }

    public async Task<RemoteDownloadedAudio> DownloadAudioAsync(
        YouTubeRemoteMediaSource source, RemoteMediaMetadata metadata, BrowserSession? session, IProgress<RemoteDownloadProgress> progress, CancellationToken cancellationToken)
    {
        DownloadCallCount++;
        concurrentDownloadCount++;
        MaximumConcurrentDownloadCount = Math.Max(MaximumConcurrentDownloadCount, concurrentDownloadCount);
        try
        {
            if (downloadDelayMilliseconds > 0)
            {
                await Task.Delay(downloadDelayMilliseconds, cancellationToken);
            }

            var directory = Path.Combine(Path.GetTempPath(), "DidunyRemoteBatchTests-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(directory);
            var file = Path.Combine(directory, source.MediaId + ".m4a");
            await File.WriteAllTextAsync(file, "remote audio", cancellationToken);
            progress.Report(new RemoteDownloadProgress(12, 12));
            return new RemoteDownloadedAudio(file, directory);
        }
        finally
        {
            concurrentDownloadCount--;
        }
    }
}

/// <summary>Stands in for the Mac <c>URLError(.networkConnectionLost)</c>: a job that may still finish.</summary>
internal sealed class JobInterruptedTestException : Exception;

internal sealed class BatchTestTranscriber(
    int delayMilliseconds = 20,
    string? preflightError = null,
    int failureCount = 0,
    Exception? failure = null,
    IReadOnlyList<BatchJobProgress>? progressUpdates = null,
    bool waitsForRelease = false,
    BatchTranscript? transcript = null) : IFileBatchTranscriber
{
    private readonly List<TaskCompletionSource> releases = [];
    private int remainingFailures = failureCount;
    private int concurrentCount;

    public List<string> TranscribedFileNames { get; } = [];

    public List<FileTranscriptionSettingsSnapshot> ReceivedSettings { get; } = [];

    public List<string> ReceivedAudioPaths { get; } = [];

    public List<double?> ReceivedDurations { get; } = [];

    public List<long?> ReceivedFrameCounts { get; } = [];

    public List<string?> ReceivedResumeJobIds { get; } = [];

    public int MaximumConcurrentCount { get; private set; }

    public string? PreflightErrorMessage { get; set; } = preflightError;

    public string? PreflightError(FileTranscriptionSettingsSnapshot settings) => PreflightErrorMessage;

    public async Task<BatchTranscript> TranscribeAsync(
        string audioPath,
        FileTranscriptionSettingsSnapshot settings,
        string source,
        double? sourceDurationSeconds,
        string? resumeJobId,
        Action<string> onJobSubmitted,
        Action<BatchJobProgress> onUpdate,
        CancellationToken cancellationToken)
    {
        ReceivedAudioPaths.Add(audioPath);
        ReceivedDurations.Add(sourceDurationSeconds);
        ReceivedFrameCounts.Add(FrameCount(audioPath));
        ReceivedResumeJobIds.Add(resumeJobId);
        if (resumeJobId is null)
        {
            onJobSubmitted("test-job");
        }

        TranscribedFileNames.Add(Path.GetFileName(audioPath));
        ReceivedSettings.Add(settings);
        concurrentCount++;
        MaximumConcurrentCount = Math.Max(MaximumConcurrentCount, concurrentCount);
        try
        {
            foreach (var update in progressUpdates ?? [])
            {
                onUpdate(update);
                await Task.Delay(10, cancellationToken);
            }

            if (waitsForRelease)
            {
                var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                releases.Add(release);
                await release.Task;
            }
            else
            {
                await Task.Delay(delayMilliseconds, cancellationToken);
            }

            if (remainingFailures > 0)
            {
                remainingFailures--;
                throw failure ?? new InvalidOperationException("transcription failed");
            }

            return transcript ?? new BatchTranscript("Transcript for " + Path.GetFileName(audioPath));
        }
        finally
        {
            concurrentCount--;
        }
    }

    public bool JobMayStillFinish(Exception error) => error is JobInterruptedTestException;

    public void ReleaseAll()
    {
        var pending = releases.ToList();
        releases.Clear();
        pending.ForEach(r => r.TrySetResult());
    }

    /// <summary>Frames of a 16-bit mono WAV (Mac: <c>AVAudioFile.length</c>); null for anything else.</summary>
    private static long? FrameCount(string path)
    {
        try
        {
            var bytes = File.ReadAllBytes(path);
            return bytes.Length >= 44 && Encoding.ASCII.GetString(bytes, 0, 4) == "RIFF" ? (bytes.Length - 44) / 2 : null;
        }
        catch (IOException)
        {
            return null;
        }
    }
}

internal sealed class BatchTestRecordingStore(
    BatchTranscriptionDuplicate? duplicate = null,
    ImportedMediaIdentity? matchingSourceIdentity = null,
    BatchTranscriptionDuplicate? remoteDuplicate = null,
    string? matchingRemoteMediaId = null,
    bool storesRemoteAudio = false,
    Guid? existingRecordingId = null,
    string? audioFilePath = null,
    Recording? savedRecording = null) : IBatchRecordingStore
{
    private readonly Dictionary<Guid, string> storedAudioPaths = existingRecordingId is { } id && audioFilePath is { } path
        ? new() { [id] = path }
        : [];

    public IReadOnlyList<TranscriptArtifact> UpdatedCaptionArtifacts { get; private set; } = [];

    public BatchTranscript? CompletedTranscript { get; private set; }

    public GeneratedTranscriptProvenance? CompletedProvenance { get; private set; }

    public string? CompletedEngine { get; private set; }

    public BatchTranscriptionDuplicate? CompletedDuplicate(ImportedMediaIdentity sourceIdentity) =>
        matchingSourceIdentity is not null && matchingSourceIdentity != sourceIdentity ? null : duplicate;

    public BatchTranscriptionDuplicate? CompletedDuplicate(string remoteProvider, string mediaId) =>
        matchingRemoteMediaId is null || matchingRemoteMediaId == mediaId ? remoteDuplicate : null;

    public BatchTranscriptionDuplicate? CompletedDuplicate(RemoteMediaSourceMetadata remoteMetadata, double durationSeconds) => null;

    public Task<Guid?> SavePreparedAudioAsync(string audioPath, double durationSeconds, ImportedMediaIdentity sourceIdentity) =>
        Task.FromResult<Guid?>(null);

    public Task<Guid?> SavePreparedAudioAsync(
        string audioPath, double durationSeconds, RemoteMediaSourceMetadata remoteMetadata, IReadOnlyList<TranscriptArtifact> sourceCaptionArtifacts)
    {
        if (!storesRemoteAudio)
        {
            return Task.FromResult<Guid?>(null);
        }

        var recordingId = Guid.NewGuid();
        var stored = Path.Combine(Path.GetTempPath(), $"DidunyStoredRemote-{recordingId}.m4a");
        File.Copy(audioPath, stored);
        storedAudioPaths[recordingId] = stored;
        return Task.FromResult<Guid?>(recordingId);
    }

    public string? AudioFilePath(Guid recordingId) => storedAudioPaths.GetValueOrDefault(recordingId);

    public Recording? StoredRecording(Guid recordingId) => savedRecording?.Id == recordingId ? savedRecording : null;

    public Task MarkProcessingAsync(Guid recordingId) => Task.CompletedTask;

    public Task MarkCompletedAsync(Guid recordingId, BatchTranscript transcript, GeneratedTranscriptProvenance? provenance, string? engine)
    {
        CompletedTranscript = transcript;
        CompletedProvenance = provenance;
        CompletedEngine = engine;
        return Task.CompletedTask;
    }

    public Task MarkFailedAsync(Guid recordingId, string error) => Task.CompletedTask;

    public Task MarkUnprocessedAsync(Guid recordingId) => Task.CompletedTask;

    public Task UpdateSourceCaptionArtifactsAsync(Guid recordingId, IReadOnlyList<TranscriptArtifact> artifacts)
    {
        UpdatedCaptionArtifacts = artifacts;
        return Task.CompletedTask;
    }
}

internal sealed class BatchTestPersistence : IBatchPersistence
{
    public Guid BatchId { get; } = Guid.NewGuid();

    public string? CreatedName { get; private set; }

    public string? CreatedDescription { get; private set; }

    public List<Guid> RecordingIds { get; private set; } = [];

    public bool DidClose { get; private set; }

    public bool DidReopen { get; private set; }

    public int CreateCount { get; private set; }

    public Guid CreateBatch(string name, string description, IReadOnlyList<Guid> recordingIds)
    {
        CreateCount++;
        CreatedName = name;
        CreatedDescription = description;
        RecordingIds = [.. recordingIds];
        return BatchId;
    }

    public void AddRecordingIds(IReadOnlyList<Guid> recordingIds, Guid batchId)
    {
        foreach (var id in recordingIds.Where(id => !RecordingIds.Contains(id)))
        {
            RecordingIds.Add(id);
        }
    }

    public void ReplaceRecordingIds(IReadOnlyList<Guid> recordingIds, Guid batchId) => RecordingIds = [.. recordingIds];

    public void ReplaceWorkItems(IReadOnlyList<BatchTranscriptionItem> items, Guid batchId)
    {
    }

    public void ReopenBatch(Guid batchId) => DidReopen = true;

    public void CloseBatch(Guid batchId) => DidClose = true;
}
