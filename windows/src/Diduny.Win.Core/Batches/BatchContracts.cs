using Diduny.Win.Core.Engines;
using Diduny.Win.Core.Library;

namespace Diduny.Win.Core.Batches;

// Port of: BatchTranscriptionItem.Status (Diduny/Core/Services/FileTranscriptionBatchService.swift)
public enum BatchItemStatus
{
    Queued, CheckingLink, CheckingDuplicate, RetrievingCaptions, Downloading, Preparing, Uploading, Processing,
    Finalizing, Completed, PartialResult, Duplicate, AuthorizationPaused, Failed, Cancelled,
}

// Port of: BatchTranscriptionItem.RemoteArtifactWork
public enum RemoteArtifactWork { All, CaptionsOnly, TranscriptOnly }

// Port of: ImportedMediaIdentity
public sealed record ImportedMediaIdentity(string FileName, long? FileSizeBytes);

// Port of: YouTubeRemoteMediaSource (Diduny/Core/Services/RemoteMediaService.swift)
public sealed record YouTubeRemoteMediaSource(string MediaId, Uri CanonicalUrl)
{
    public const string Provider = "youtube";
}

public enum RemoteCaptionKind { Authored, Automatic }

// Port of: RemoteCaptionTrack
public sealed record RemoteCaptionTrack(string LanguageCode, string DisplayName, RemoteCaptionKind Kind);

// Port of: RemoteMediaMetadata
public sealed record RemoteMediaMetadata(
    RemoteMediaSourceMetadata Source, double DurationSeconds, string AudioFormatId, long? EstimatedAudioBytes,
    RemoteCaptionTrack? PreferredCaption);

// Port of: BatchTranscriptionItem. JSON names and the Swift enum form: spec 14 section 1.
public sealed record BatchTranscriptionItem
{
    public required Guid Id { get; init; }
    public required Uri SourceUrl { get; init; }
    public required ImportedMediaIdentity SourceIdentity { get; init; }
    public YouTubeRemoteMediaSource? RemoteSource { get; init; }
    public RemoteMediaMetadata? RemoteMetadata { get; init; }
    public double? DurationSeconds { get; init; }
    public BatchItemStatus Status { get; init; }
    public string? TranscriptionText { get; init; }
    public Guid? RecordingId { get; init; }
    public string? ErrorMessage { get; init; }
    public double? ProgressFraction { get; init; }
    public long? DownloadedBytes { get; init; }
    public long? TotalDownloadBytes { get; init; }
    public IReadOnlyList<TranscriptArtifact> SourceCaptionArtifacts { get; init; } = [];
    public string? CaptionErrorMessage { get; init; }
    public RemoteArtifactWork RemoteArtifactWork { get; init; }
    public Uri? DownloadedAudioUrl { get; init; }
    public string? CloudJobId { get; init; }
    public AudioTrimRange? CloudJobTrimRange { get; init; }
    public DateTimeOffset? StartedAt { get; init; }
    public DateTimeOffset? FinishedAt { get; init; }
}

// Port of: TranscriptionBatch (Diduny/Core/Storage/TranscriptionBatchStorage.swift)
public sealed record TranscriptionBatch
{
    public required Guid Id { get; init; }
    public required string Name { get; init; }
    public string Description { get; init; } = "";
    public required DateTimeOffset CreatedAt { get; init; }
    public bool IsProcessingClosed { get; init; }
    public IReadOnlyList<Guid> RecordingIds { get; init; } = [];
    public IReadOnlyList<BatchTranscriptionItem>? WorkItems { get; init; }
    public bool? IsRecordingGroup { get; init; }
}

public sealed record PreparedAudio(string WavPath, double DurationSeconds);

public enum MediaPreparationFailure { NoAudioTrack, InvalidDuration, DurationLimitExceeded, UnsupportedFormat, MediaFoundationMissing, ExtractionFailed }

public sealed class MediaPreparationException(MediaPreparationFailure failure, string? detail = null) : Exception(failure.ToString())
{
    public MediaPreparationFailure Failure { get; } = failure;

    /// <summary>HRESULT in hex for ExtractionFailed; never a path or system text.</summary>
    public string? Detail { get; } = detail;
}

/// <summary>Decodes a media file to a temporary 16 kHz mono 16-bit WAV. Refuses over 300 minutes.</summary>
public interface IImportedMediaPreparer
{
    Task<PreparedAudio> PrepareAsync(string sourcePath, CancellationToken cancellationToken);
}

// Port of: BrowserKind. Raw values are the Mac ones (selection ids stay compatible).
public enum BrowserKind { Brave, Chrome, Edge, Firefox, Zen }

// Port of: BrowserSession. ProfileId: Chromium folder name or Firefox profile path.
public sealed record BrowserSession(BrowserKind Browser, string? ProfileId, string? ProfileName);

public sealed record RemoteDownloadedAudio(string FilePath, string TemporaryDirectory);

public sealed record RemoteDownloadProgress(long DownloadedBytes, long? TotalBytes);

// Port of: RemoteMediaExtractorError
public enum RemoteMediaFailure
{
    RuntimeUnavailable, MalformedMetadata, SourceIdentityMismatch, UnsupportedLiveStream, UnsupportedDrm,
    NoAudioOnlyStream, AuthorizationRequired, BrowserCookiesUnavailable, BotVerificationRequired,
    SourceUnavailable, ExtractorOutdated, InsufficientDiskSpace, AcquisitionFailed,
}

public sealed class RemoteMediaException(RemoteMediaFailure failure) : Exception(failure.ToString())
{
    public RemoteMediaFailure Failure { get; } = failure;

    public bool RequiresBrowserRecovery => Failure is RemoteMediaFailure.AuthorizationRequired
        or RemoteMediaFailure.BrowserCookiesUnavailable or RemoteMediaFailure.BotVerificationRequired;
}

/// <summary>yt-dlp behind the sandbox. A null session means public access (no browser cookies).</summary>
public interface IRemoteMediaExtractor
{
    Task<RemoteMediaMetadata> MetadataAsync(YouTubeRemoteMediaSource source, BrowserSession? session, CancellationToken cancellationToken);

    Task<TranscriptArtifact?> RetrieveCaptionAsync(YouTubeRemoteMediaSource source, RemoteMediaMetadata metadata, BrowserSession? session, CancellationToken cancellationToken);

    Task<RemoteDownloadedAudio> DownloadAudioAsync(YouTubeRemoteMediaSource source, RemoteMediaMetadata metadata, BrowserSession? session, IProgress<RemoteDownloadProgress> progress, CancellationToken cancellationToken);
}

public sealed record BatchSources(IReadOnlyList<string> FilePaths, IReadOnlyList<YouTubeRemoteMediaSource> RemoteSources, IReadOnlyList<Guid> ExistingRecordingIds);

/// <summary>The running batch, for the UI. Events and calls on the UI thread.</summary>
public interface IFileTranscriptionBatches
{
    event Action? Changed;

    IReadOnlyList<BatchTranscriptionItem> Items { get; }

    bool IsProcessing { get; }

    Guid? ActiveBatchId { get; }

    Guid? LastCreatedBatchId { get; }

    /// <summary>Localized text, as the Mac stores it.</summary>
    string? BatchError { get; }

    bool IsActive(Guid itemId);

    /// <summary><paramref name="engine"/>: the composer's pick (Mac PR #128); null = Files engine from Modes.</summary>
    bool BeginBatch(BatchSources sources, string name, string description, EngineChoice? engine);

    bool Append(TranscriptionBatch batch, BatchSources sources);

    bool CanResume(TranscriptionBatch batch);

    void Resume(TranscriptionBatch batch, IReadOnlySet<Guid>? retrying = null);

    void Retry(IReadOnlySet<Guid> itemIds);

    void RetryFailed();

    void RetryAuthorization();

    void CancelAll();
}
