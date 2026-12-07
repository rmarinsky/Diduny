using Diduny.Win.Core.Batches;
using Diduny.Win.Core.Library;

namespace Diduny.Win.Core.Presentation.Batches;

/// <summary>How the status line of a batch item is colored (spec 14 section 8.2).</summary>
public enum BatchItemTone
{
    Secondary,
    Warning,
    Error,
}

/// <summary>
/// The batch rules the Recordings page shows: status keys, inspector filters, item colors and the composer's enable
/// rule. Pure, so it is tested.
/// </summary>
// P9 integration: list status, search, display names and Markdown are S1's ports (TranscriptionBatchExtensions and
// BatchItems in Batches/TranscriptionBatchModel.cs); this file keeps only the UI rules.
public static class BatchPresentation
{
    /// <summary>Resource key of a batch status (OPEN-QUESTION Q101: localized, the Mac shows the raw English value).</summary>
    public static string StatusKey(TranscriptionBatchStatus status) => status switch
    {
        TranscriptionBatchStatus.Processing => "Batch_StatusProcessing",
        TranscriptionBatchStatus.Completed => "Batch_StatusCompleted",
        _ => "Batch_StatusCompletedWithIssues",
    };

    // Port of: BatchTranscriptionItem.Status.displayName (Diduny/Features/Transcription/BatchTranscriptionProgressViews.swift)
    public static string ItemStatusKey(BatchItemStatus status) => "Batch_Item" + status;

    /// <summary>Spinner (and bar with progress) while the service works on the item and it is not terminal.</summary>
    public static bool ShowsSpinner(bool activeInService, BatchItemStatus status) => activeInService && !status.IsTerminal();

    public static BatchItemTone Tone(BatchItemStatus status) => status switch
    {
        BatchItemStatus.AuthorizationPaused or BatchItemStatus.PartialResult => BatchItemTone.Warning,
        BatchItemStatus.Failed => BatchItemTone.Error,
        _ => BatchItemTone.Secondary,
    };

    /// <summary>Port of: BatchTranscriptionStatusView.retryButton. "Retry" under a cancelled item, and under a file item that failed or has a partial result (YouTube items use the recovery box).</summary>
    public static bool ShowsRetry(BatchTranscriptionItem item) =>
        item.Status == BatchItemStatus.Cancelled
        || (item.RemoteSource is null && item.Status is BatchItemStatus.Failed or BatchItemStatus.PartialResult);

    // Port of: BatchTranscriptionStatusView.browserRecovery condition
    public static bool ShowsBrowserRecovery(BatchTranscriptionItem item) =>
        item.RemoteSource is not null && item.Status is BatchItemStatus.AuthorizationPaused or BatchItemStatus.Failed or BatchItemStatus.PartialResult;

    /// <summary>Whole percent of a known progress, else null ("NN%" in the status view).</summary>
    public static int? Percent(BatchTranscriptionItem item) =>
        item.ProgressFraction is double fraction && double.IsFinite(fraction) && !item.Status.IsTerminal()
            ? (int)Math.Round(Math.Clamp(fraction, 0, 1) * 100, MidpointRounding.AwayFromZero)
            : null;

    // Port of: TranscriptionBatch.inspectableWorkItems / BatchInspector.inspectorStatusItems
    /// <summary>The items the inspector shows: the service's items for the running batch, else the stored ones.</summary>
    public static IReadOnlyList<BatchTranscriptionItem> InspectorItems(TranscriptionBatch batch, IFileTranscriptionBatches service)
    {
        var items = service.ActiveBatchId == batch.Id ? service.Items : batch.WorkItems ?? [];
        return [.. items.Where(i => i.Status.ShowsInBatchInspector())];
    }

    // Port of: TranscriptionBatch.retryableWorkItems
    public static bool HasRetryableItems(TranscriptionBatch batch) => batch.RetryableWorkItems().Count > 0;

    // Port of: NewTranscriptionBatchPanel.canCreate (+ Mac PR #128: files or URLs need an engine)
    /// <summary>
    /// "Create and Transcribe" is enabled with a source, the rights check and a session when there are URLs, and an
    /// engine when there are files or URLs (spec 14 section 3.2).
    /// </summary>
    public static bool CanCreate(int files, string urlText, int recordings, bool rightsAcknowledged, bool hasSession, bool hasEngine)
    {
        var hasUrls = !string.IsNullOrWhiteSpace(urlText);
        var hasSources = files > 0 || hasUrls || recordings > 0;
        return hasSources && (!hasUrls || (rightsAcknowledged && hasSession)) && (files + (hasUrls ? 1 : 0) == 0 || hasEngine);
    }

    /// <summary>The composer's URL lines as the source list shows them (Mac <c>urlLines</c>).</summary>
    public static IReadOnlyList<string> UrlLines(string urlText) =>
        [.. urlText.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries)];

    // Port of: RecordingsTranscriptText.joined (Diduny/Features/RecordingsLibrary/RecordingsLibraryView+Actions.swift)
    /// <summary>Group "Copy all": time-ordered text of the parts, each under its time.</summary>
    public static string JoinedTranscripts(IEnumerable<Recording> recordings, Func<DateTimeOffset, string> time) =>
        string.Join("\n\n", recordings
            .Where(r => r.DisplayTranscriptText is not null)
            .Select(r => time(r.CreatedAt) + "\n" + r.DisplayTranscriptText));
}
