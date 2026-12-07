using Diduny.Win.Core.Batches;
using Diduny.Win.Core.Engines;
using Diduny.Win.Core.Presentation.Batches;

namespace Diduny.Win.Main.Pages.Batches;

// P9 S3: what the batch and group UI needs (spec 14 sections 3, 7.8, 8, 10). S1 gives the real batch service, storage
// and group operations; S2 the URL rules and browser sessions (BatchComposition). The fakes in this folder serve only
// the --main-demo harness.

/// <summary>Batches and groups in <c>transcription_batches.json</c> (spec 14 sections 1.4, 10.2). Calls on the UI thread.</summary>
public interface IBatchLibrary
{
    /// <summary>Raised after <see cref="Batches"/> changed.</summary>
    event Action? Changed;

    /// <summary>Batches and groups, newest first.</summary>
    IReadOnlyList<TranscriptionBatch> Batches { get; }

    /// <summary>Set when the file could not be read ("Batches Couldn't Be Loaded").</summary>
    string? LoadErrorMessage { get; }

    /// <summary>Port of: TranscriptionBatchStorage.update. An empty name gives the default name. Throws with a localized message.</summary>
    void UpdateDetails(Guid batchId, string name, string description);

    /// <summary>Port of: RecordingsLibraryStorage.deleteBatch: the batch and its recordings (spec 14 section 13). False: nothing changed.</summary>
    Task<bool> DeleteBatchAsync(Guid batchId);

    /// <summary>Port of: RecordingsGroupAction.make (S1).</summary>
    GroupChoice GroupAction(IReadOnlyList<Guid> selected);

    /// <summary>Port of: createRecordingGroup with <c>RecordingsGroupName.defaultName</c> of the parts. Throws on a failed save.</summary>
    TranscriptionBatch CreateGroup(IReadOnlyList<Guid> recordingIds);

    /// <summary>Port of: addToRecordingGroup (skips ids in another group). Throws on a failed save.</summary>
    void AddToGroup(Guid groupId, IReadOnlyList<Guid> recordingIds);

    /// <summary>Port of: replaceRecordingIDs (Undo after Add). Throws on a failed save.</summary>
    void ReplaceRecordingIds(Guid groupId, IReadOnlyList<Guid> recordingIds);

    /// <summary>Port of: ungroup (groups only; the rows stay). Throws on a failed save.</summary>
    void Ungroup(Guid groupId);

    /// <summary>Port of: restoreGroup (Undo after Ungroup).</summary>
    void RestoreGroup(TranscriptionBatch group);
}

public enum GroupChoiceKind
{
    /// <summary>No selected recording is in a group.</summary>
    Create,

    /// <summary>Every selected recording is in this one group.</summary>
    Show,

    /// <summary>Some are in this one group; <see cref="GroupChoice.Adding"/> are in none.</summary>
    Add,

    /// <summary>Recordings of two or more groups: never merged.</summary>
    DifferentGroups,
}

/// <summary>Port of: RecordingsGroupAction.</summary>
public sealed record GroupChoice(GroupChoiceKind Kind, Guid? GroupId = null, IReadOnlyList<Guid>? Adding = null);

/// <summary>One browser session of the pickers (spec 14 section 7.4). Id <c>"&lt;browser&gt;|&lt;profile&gt;"</c>, <c>"none|"</c> for no browser.</summary>
public sealed record BrowserSessionOption(string Id, string DisplayName);

/// <summary>What <see cref="IBatchRemoteMedia.ValidateBatch"/> counts for the inspector's URL editor (spec 14 section 8.3).</summary>
public sealed record UrlValidation(IReadOnlyList<YouTubeRemoteMediaSource> Sources, int DuplicateCount, IReadOnlyList<string> InvalidValues);

/// <summary>YouTube URL rules, browser sessions and the two settings (spec 14 sections 7.1, 7.2, 7.4).</summary>
public interface IBatchRemoteMedia
{
    /// <summary>Port of: YouTubeRemoteMediaSource.normalizeBatch. Throws <see cref="FormatException"/> with the localized message of the first bad value.</summary>
    IReadOnlyList<YouTubeRemoteMediaSource> NormalizeBatch(string text);

    /// <summary>Port of: YouTubeRemoteMediaSource.validateBatch(_:excludingMediaIDs:).</summary>
    UrlValidation ValidateBatch(string text, IReadOnlySet<string> excludingMediaIds);

    /// <summary>The sessions found at the last refresh.</summary>
    IReadOnlyList<BrowserSessionOption> Sessions { get; }

    /// <summary>Looks for browsers and profiles again.</summary>
    void RefreshSessions();

    /// <summary>The stored session, when it is still found (settings <c>selectedBrowserSessionID</c>).</summary>
    string? SelectedSessionId { get; set; }

    /// <summary>Settings <c>remoteMediaRightsAcknowledged</c>.</summary>
    bool RightsAcknowledged { get; set; }

    /// <summary>Opens the video in the session's browser; returns the localized error, or null.</summary>
    string? OpenYouTube(string sessionId, Uri url);

    /// <summary>"about 30 MB" before the first YouTube use (spec 14 section 7.3); null when the tools are in place.</summary>
    string? RuntimeDownloadSize { get; }
}

/// <summary>The composer's ENGINE section (spec 14 section 3.3).</summary>
public interface IBatchEngines
{
    /// <summary>Raised when a model was downloaded, deleted or its progress changed. Any thread.</summary>
    event Action? Changed;

    IReadOnlyList<BatchEngineOption> Options { get; }

    /// <summary>The Files engine in Modes (<c>sttJobDefault.file</c>).</summary>
    JobProviderSelection FilesDefault { get; }

    /// <summary>What the no-model box offers.</summary>
    BatchModelOffer Offer { get; }

    /// <summary>0...1 while the offered model downloads; else null.</summary>
    double? OfferProgress { get; }

    void DownloadOffer();
}

/// <summary>Everything the batch and group UI uses. Set on <see cref="RecordingsPage.Batches"/>.</summary>
public sealed class BatchUiServices
{
    public required IFileTranscriptionBatches Service { get; init; }

    public required IBatchLibrary Library { get; init; }

    public required IBatchRemoteMedia RemoteMedia { get; init; }

    public required IBatchEngines Engines { get; init; }

    /// <summary>"Download more models…": Engines → Local models.</summary>
    public Action? OpenLocalModels { get; init; }

    /// <summary>The group's "Transcribe all again": the normal processing queue.</summary>
    public Func<IReadOnlyList<Guid>, Task>? Transcribe { get; init; }
}
