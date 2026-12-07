using System.Globalization;
using System.Text;
using Diduny.Win.Core.Batches;
using Diduny.Win.Core.Library;

namespace Diduny.Win.Core.Presentation.Batches;

// Port of: TranscriptionBatch.Status (Diduny/Core/Storage/TranscriptionBatchStorage.swift)
/// <summary>The batch status the Batches list shows (spec 14 section 1.3). Shown, not stored.</summary>
public enum BatchStatusKind
{
    Processing,
    Completed,
    CompletedWithIssues,
}

/// <summary>How the status line of a batch item is colored (spec 14 section 8.2).</summary>
public enum BatchItemTone
{
    Secondary,
    Warning,
    Error,
}

/// <summary>
/// The batch rules the Recordings page shows: list status, inspector filters, status names and colors, the composer's
/// enable rule, search and Copy All. Pure, so it is tested.
/// </summary>
// P9 integration: S1 may port TranscriptionBatch.status / matches / markdown next to TranscriptionBatchStorage. Then
// this file calls S1's versions and keeps only the UI parts.
public static class BatchPresentation
{
    // Port of: TranscriptionBatch.status(in:)
    public static BatchStatusKind Status(TranscriptionBatch batch, IReadOnlyList<Recording> recordings)
    {
        if (!batch.IsProcessingClosed)
        {
            return BatchStatusKind.Processing;
        }

        if (batch.WorkItems?.Any(i => i.Status is not (BatchItemStatus.Completed or BatchItemStatus.Duplicate)) == true)
        {
            return BatchStatusKind.CompletedWithIssues;
        }

        var byId = recordings.ToDictionary(r => r.Id);
        var done = batch.RecordingIds.All(id => byId.TryGetValue(id, out var row)
            && row.Status is ProcessingStatus.Transcribed or ProcessingStatus.Translated);
        return done ? BatchStatusKind.Completed : BatchStatusKind.CompletedWithIssues;
    }

    /// <summary>Resource key of a batch status (OPEN-QUESTION Q101: localized, the Mac shows the raw English value).</summary>
    public static string StatusKey(BatchStatusKind status) => status switch
    {
        BatchStatusKind.Processing => "Batch_StatusProcessing",
        BatchStatusKind.Completed => "Batch_StatusCompleted",
        _ => "Batch_StatusCompletedWithIssues",
    };

    // Port of: BatchTranscriptionItem.Status.displayName (Diduny/Features/Transcription/BatchTranscriptionProgressViews.swift)
    public static string ItemStatusKey(BatchItemStatus status) => "Batch_Item" + status;

    // Port of: BatchTranscriptionItem.Status.showsInBatchInspector
    public static bool ShowsInInspector(BatchItemStatus status) => status is not (BatchItemStatus.Completed or BatchItemStatus.Duplicate);

    /// <summary>Spinner (and bar with progress) while the service works on the item and it is not terminal.</summary>
    public static bool ShowsSpinner(bool activeInService, BatchItemStatus status) => activeInService && !IsTerminal(status);

    public static bool IsTerminal(BatchItemStatus status) => status is BatchItemStatus.Completed or BatchItemStatus.PartialResult
        or BatchItemStatus.Duplicate or BatchItemStatus.Failed or BatchItemStatus.Cancelled;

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
        item.ProgressFraction is double fraction && double.IsFinite(fraction) && !IsTerminal(item.Status)
            ? (int)Math.Round(Math.Clamp(fraction, 0, 1) * 100, MidpointRounding.AwayFromZero)
            : null;

    // Port of: BatchTranscriptionItem.displayName
    public static string DisplayName(BatchTranscriptionItem item) =>
        item.RemoteMetadata?.Source.Title
        ?? (item.RemoteSource is null ? LastPathPart(item.SourceUrl) : item.SourceUrl.AbsoluteUri);

    private static string LastPathPart(Uri url)
    {
        var path = url.IsFile ? url.LocalPath : Uri.UnescapeDataString(url.AbsolutePath);
        var trimmed = path.TrimEnd('/', '\\');
        var cut = trimmed.LastIndexOfAny(['/', '\\']);
        return cut < 0 ? trimmed : trimmed[(cut + 1)..];
    }

    // Port of: TranscriptionBatch.inspectableWorkItems / BatchInspector.inspectorStatusItems
    /// <summary>The items the inspector shows: the service's items for the running batch, else the stored ones.</summary>
    public static IReadOnlyList<BatchTranscriptionItem> InspectorItems(TranscriptionBatch batch, IFileTranscriptionBatches service)
    {
        var items = service.ActiveBatchId == batch.Id ? service.Items : batch.WorkItems ?? [];
        return [.. items.Where(i => ShowsInInspector(i.Status))];
    }

    // Port of: TranscriptionBatch.retryableWorkItems
    public static bool HasRetryableItems(TranscriptionBatch batch) =>
        batch.WorkItems?.Any(i => ShowsInInspector(i.Status)) == true;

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

    // Port of: TranscriptionBatch.matches(_:recordings:)
    public static bool Matches(TranscriptionBatch batch, string query, IReadOnlyList<Recording> recordings, Func<Recording, string> typeName)
    {
        var normalized = query.Trim();
        if (normalized.Length == 0)
        {
            return true;
        }

        bool Has(string? value) => value?.Contains(normalized, StringComparison.CurrentCultureIgnoreCase) == true;
        if (Has(batch.Name) || Has(batch.Description))
        {
            return true;
        }

        var members = batch.RecordingIds.ToHashSet();
        foreach (var recording in recordings.Where(r => members.Contains(r.Id)))
        {
            string?[] fields =
            [
                recording.Title, recording.Description, recording.SourceFileName, recording.RemoteSource?.Title,
                recording.RemoteSource?.ChannelName, recording.RemoteSource?.Description, recording.RemoteSource?.CanonicalUrl,
                typeName(recording), recording.TranscriptionText,
            ];
            if (fields.Any(Has) || recording.ResolvedTranscriptHistory.Any(v => Has(v.Text)))
            {
                return true;
            }
        }

        return batch.WorkItems?.Any(i => Has(DisplayName(i)) || Has(i.ErrorMessage)) == true;
    }

    // Port of: TranscriptionBatch.markdown(recordings:)
    /// <summary>
    /// Copy All. The section words stay English, as on the Mac; <paramref name="title"/>, <paramref name="typeName"/> and
    /// <paramref name="statusName"/> give the row's display title, type name and status name.
    /// </summary>
    public static string Markdown(
        TranscriptionBatch batch,
        IReadOnlyList<Recording> recordings,
        Func<Recording, string> title,
        Func<Recording, string> typeName,
        Func<ProcessingStatus, string> statusName)
    {
        var byId = recordings.ToDictionary(r => r.Id);
        var workItems = batch.WorkItems ?? [];
        var workItemRecordingIds = workItems.Where(i => i.RecordingId is not null).Select(i => i.RecordingId!.Value).ToHashSet();
        var parts = new List<string>();

        var header = new StringBuilder("# ").Append(batch.Name);
        if (batch.Description.Length > 0)
        {
            header.Append("\n\n").Append(batch.Description);
        }

        header.Append("\n\nCreated: ").Append(Iso8601(batch.CreatedAt));
        parts.Add(header.ToString());

        foreach (var id in batch.RecordingIds.Where(id => !workItemRecordingIds.Contains(id)))
        {
            if (byId.TryGetValue(id, out var recording))
            {
                parts.Add(RecordingMarkdown(recording, title, typeName, statusName));
            }
        }

        foreach (var item in workItems)
        {
            if (item.RecordingId is Guid rowId && byId.TryGetValue(rowId, out var recording))
            {
                parts.Add(RecordingMarkdown(recording, title, typeName, statusName));
                continue;
            }

            var source = item.RemoteSource is null ? "File Transcription" : "YouTube";
            parts.Add($"## {DisplayName(item)}\n\nType: {source}\n\n[Transcript unavailable — {item.ErrorMessage ?? "Not completed"}]");
        }

        return string.Join("\n\n", parts);
    }

    private static string RecordingMarkdown(Recording recording, Func<Recording, string> title, Func<Recording, string> typeName, Func<ProcessingStatus, string> statusName)
    {
        var total = (long)Math.Max(0, Math.Round(recording.DurationSeconds, MidpointRounding.AwayFromZero));
        var hours = total / 3600;
        var minutes = total % 3600 / 60;
        var seconds = total % 60;
        var duration = hours > 0
            ? string.Create(CultureInfo.InvariantCulture, $"{hours}:{minutes:00}:{seconds:00}")
            : string.Create(CultureInfo.InvariantCulture, $"{minutes}:{seconds:00}");
        var metadata = new List<string>
        {
            "Type: " + typeName(recording),
            "Duration: " + duration,
            "Date: " + Iso8601(recording.CreatedAt),
        };
        if (!string.IsNullOrEmpty(recording.Description))
        {
            metadata.Add("Description: " + recording.Description);
        }

        if (recording.RemoteSource?.CanonicalUrl is { } url)
        {
            metadata.Add("Source URL: " + url);
        }

        var versions = recording.ResolvedTranscriptHistory;
        var history = versions.Count == 0
            ? $"[Transcript unavailable — {statusName(recording.Status)}]"
            : string.Join("\n\n", versions.Select(version =>
            {
                var heading = version.Kind switch
                {
                    TranscriptVersion.VersionKind.Cloud => "Cloud",
                    TranscriptVersion.VersionKind.Local => "Local",
                    _ => "Translation",
                };
                if (version.Kind == TranscriptVersion.VersionKind.Translation && version.SourceLanguageCode is { } from && version.TargetLanguageCode is { } to)
                {
                    heading += $" · {from} → {to}";
                }

                var details = new List<string> { "Processed: " + Iso8601(version.CreatedAt) };
                if (version.Provider is { } provider)
                {
                    details.Add("Provider: " + provider);
                }

                if (version.ModelIdentifier is { } model)
                {
                    details.Add("Model: " + model);
                }

                return $"### {heading}\n\n{string.Join("\n", details)}\n\n{version.DisplayText}";
            }));
        return $"## {title(recording)}\n\n{string.Join("\n", metadata)}\n\n{history}";
    }

    /// <summary>Swift <c>Date.formatted(.iso8601)</c>: UTC, no fractional seconds.</summary>
    public static string Iso8601(DateTimeOffset at) => at.ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);

    // Port of: RecordingsTranscriptText.joined (Diduny/Features/RecordingsLibrary/RecordingsLibraryView+Actions.swift)
    /// <summary>Group "Copy all": time-ordered text of the parts, each under its time.</summary>
    public static string JoinedTranscripts(IEnumerable<Recording> recordings, Func<DateTimeOffset, string> time) =>
        string.Join("\n\n", recordings
            .Where(r => r.DisplayTranscriptText is not null)
            .Select(r => time(r.CreatedAt) + "\n" + r.DisplayTranscriptText));
}
