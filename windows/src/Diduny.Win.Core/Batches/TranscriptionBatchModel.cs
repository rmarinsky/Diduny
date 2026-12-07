using System.Globalization;
using Diduny.Win.Core.Library;

namespace Diduny.Win.Core.Batches;

// Port of: TranscriptionBatchStatus (Diduny/Core/Storage/TranscriptionBatchStorage.swift). Shown, not stored.
public enum TranscriptionBatchStatus
{
    Processing,
    Completed,
    CompletedWithIssues,
}

// Port of: BatchTranscriptionItem init, displayName and Status.isTerminal / showsInBatchInspector
// (Diduny/Core/Services/FileTranscriptionBatchService.swift)
public static class BatchItems
{
    public static bool IsTerminal(this BatchItemStatus status) => status is BatchItemStatus.Completed
        or BatchItemStatus.PartialResult or BatchItemStatus.Duplicate or BatchItemStatus.Failed or BatchItemStatus.Cancelled;

    public static bool ShowsInBatchInspector(this BatchItemStatus status) =>
        status is not (BatchItemStatus.Completed or BatchItemStatus.Duplicate);

    /// <summary>A queued file item: the standardized full path, its name and size at pick time.</summary>
    public static BatchTranscriptionItem ForFile(string path, Guid? id = null)
    {
        var full = Path.GetFullPath(path);
        return new BatchTranscriptionItem
        {
            Id = id ?? Guid.NewGuid(),
            SourceUrl = new Uri(full),
            SourceIdentity = Identity(full),
            Status = BatchItemStatus.Queued,
        };
    }

    /// <summary>A queued YouTube item; its identity is the canonical URL's last part, with no size.</summary>
    public static BatchTranscriptionItem ForRemote(YouTubeRemoteMediaSource source, Guid? id = null)
    {
        ArgumentNullException.ThrowIfNull(source);
        return new BatchTranscriptionItem
        {
            Id = id ?? Guid.NewGuid(),
            SourceUrl = source.CanonicalUrl,
            SourceIdentity = new ImportedMediaIdentity(LastPathComponent(source.CanonicalUrl), null),
            RemoteSource = source,
            Status = BatchItemStatus.Queued,
        };
    }

    // Port of: ImportedMediaIdentity.init(sourceURL:)
    public static ImportedMediaIdentity Identity(string path)
    {
        long? size = null;
        try
        {
            if (File.Exists(path))
            {
                size = new FileInfo(path).Length;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
        }

        return new ImportedMediaIdentity(Path.GetFileName(path), size);
    }

    /// <summary>The local path of a file item.</summary>
    public static string SourcePath(this BatchTranscriptionItem item)
    {
        ArgumentNullException.ThrowIfNull(item);
        return item.SourceUrl.IsFile ? item.SourceUrl.LocalPath : item.SourceUrl.OriginalString;
    }

    /// <summary>The video title, else the file name, else the URL.</summary>
    public static string DisplayName(this BatchTranscriptionItem item)
    {
        ArgumentNullException.ThrowIfNull(item);
        return item.RemoteMetadata?.Source.Title
            ?? (item.RemoteSource is null ? LastPathComponent(item.SourceUrl) : item.SourceUrl.AbsoluteUri);
    }

    private static string LastPathComponent(Uri url) =>
        url.IsFile ? Path.GetFileName(url.LocalPath) : Uri.UnescapeDataString(url.Segments.LastOrDefault()?.TrimEnd('/') ?? string.Empty);
}

// Port of: TranscriptionBatch status(in:), retryableWorkItems, inspectableWorkItems, matches, markdown
// (Diduny/Core/Storage/TranscriptionBatchStorage.swift)
public static class TranscriptionBatchExtensions
{
    public static TranscriptionBatchStatus Status(this TranscriptionBatch batch, IEnumerable<Recording> recordings)
    {
        ArgumentNullException.ThrowIfNull(batch);
        if (!batch.IsProcessingClosed)
        {
            return TranscriptionBatchStatus.Processing;
        }

        if (batch.WorkItems?.Any(i => i.Status is not (BatchItemStatus.Completed or BatchItemStatus.Duplicate)) == true)
        {
            return TranscriptionBatchStatus.CompletedWithIssues;
        }

        var byId = recordings.ToDictionary(r => r.Id);
        return batch.RecordingIds.All(id => byId.TryGetValue(id, out var r)
            && r.Status is ProcessingStatus.Transcribed or ProcessingStatus.Translated)
            ? TranscriptionBatchStatus.Completed
            : TranscriptionBatchStatus.CompletedWithIssues;
    }

    public static IReadOnlyList<BatchTranscriptionItem> RetryableWorkItems(this TranscriptionBatch batch) =>
        [.. (batch?.WorkItems ?? []).Where(i => i.Status is not (BatchItemStatus.Completed or BatchItemStatus.Duplicate))];

    public static IReadOnlyList<BatchTranscriptionItem> InspectableWorkItems(this TranscriptionBatch batch) => batch?.WorkItems ?? [];

    /// <summary>Mac <c>libraryDisplayName</c> in English; the app passes its localized names.</summary>
    public static string EnglishTypeName(Recording recording)
    {
        ArgumentNullException.ThrowIfNull(recording);
        return recording.IsYouTubeVideo ? "YouTube Video" : recording.Type switch
        {
            RecordingType.Voice => "Voice",
            RecordingType.Translation => "Translation",
            RecordingType.Meeting => "Meeting",
            RecordingType.MeetingTranslation => "Meeting Translation",
            _ => "File Transcription",
        };
    }

    public static string EnglishStatusName(ProcessingStatus status) => status switch
    {
        ProcessingStatus.Unprocessed => "Unprocessed",
        ProcessingStatus.Processing => "Processing",
        ProcessingStatus.Transcribed => "Transcribed",
        ProcessingStatus.Translated => "Translated",
        ProcessingStatus.Failed => "Failed",
        ProcessingStatus.PartiallyRecovered => "Partially Recovered",
        ProcessingStatus.Recording => "Recording",
        _ => "Needs Processing",
    };

    public static bool Matches(this TranscriptionBatch batch, string query, IEnumerable<Recording> recordings, Func<Recording, string>? typeName = null)
    {
        ArgumentNullException.ThrowIfNull(batch);
        var normalized = (query ?? string.Empty).Trim();
        if (normalized.Length == 0)
        {
            return true;
        }

        typeName ??= EnglishTypeName;
        if (Contains(batch.Name, normalized) || Contains(batch.Description, normalized))
        {
            return true;
        }

        var members = batch.RecordingIds.ToHashSet();
        var memberMatch = recordings.Any(recording => members.Contains(recording.Id)
            && (new[]
            {
                recording.Title, recording.Description, recording.SourceFileName, recording.RemoteSource?.Title,
                recording.RemoteSource?.ChannelName, recording.RemoteSource?.Description, recording.RemoteSource?.CanonicalUrl,
                typeName(recording), recording.TranscriptionText,
            }.Any(v => v is not null && Contains(v, normalized))
                || recording.ResolvedTranscriptHistory.Any(v => Contains(v.Text, normalized))));
        return memberMatch || batch.WorkItems?.Any(i => Contains(i.DisplayName(), normalized)
            || (i.ErrorMessage is { } error && Contains(error, normalized))) == true;
    }

    /// <summary>Copy All and Save as Markdown: the members not made by a work item, then the work items in order.</summary>
    /// <param name="title">The row title the app shows; default <c>RecordingsSearch.DisplayTitle</c>.</param>
    public static string Markdown(
        this TranscriptionBatch batch,
        IEnumerable<Recording> recordings,
        Func<Recording, string>? typeName = null,
        Func<ProcessingStatus, string>? statusName = null,
        Func<Recording, string>? title = null)
    {
        ArgumentNullException.ThrowIfNull(batch);
        typeName ??= EnglishTypeName;
        var types = typeName;
        statusName ??= EnglishStatusName;
        title ??= r => Diduny.Win.Core.Library.Search.RecordingsSearch.DisplayTitle(r, types(r));
        var byId = recordings.ToDictionary(r => r.Id);
        var workItemRecordingIds = (batch.WorkItems ?? []).Select(i => i.RecordingId).OfType<Guid>().ToHashSet();
        var recordingsMarkdown = batch.RecordingIds.Where(id => !workItemRecordingIds.Contains(id))
            .Select(id => byId.TryGetValue(id, out var r) ? RecordingMarkdown(r, typeName, statusName, title) : null)
            .OfType<string>();
        var workItemsMarkdown = (batch.WorkItems ?? []).Select(item =>
        {
            if (item.RecordingId is { } id && byId.TryGetValue(id, out var recording))
            {
                return RecordingMarkdown(recording, typeName, statusName, title);
            }

            var source = item.RemoteSource is null ? "File Transcription" : "YouTube";
            return $"## {item.DisplayName()}\n\nType: {source}\n\n[Transcript unavailable — {item.ErrorMessage ?? "Not completed"}]";
        });
        var header = $"# {batch.Name}";
        if (batch.Description.Length > 0)
        {
            header += $"\n\n{batch.Description}";
        }

        header += $"\n\nCreated: {LibraryJson.FormatDate(batch.CreatedAt)}";
        return string.Join("\n\n", new[] { header }.Concat(recordingsMarkdown).Concat(workItemsMarkdown));
    }

    private static string RecordingMarkdown(
        Recording recording, Func<Recording, string> typeName, Func<ProcessingStatus, string> statusName, Func<Recording, string> title)
    {
        var totalSeconds = Math.Max(0, (int)Math.Round(recording.DurationSeconds, MidpointRounding.AwayFromZero));
        var hours = totalSeconds / 3600;
        var minutes = totalSeconds % 3600 / 60;
        var seconds = totalSeconds % 60;
        var duration = hours > 0
            ? string.Format(CultureInfo.InvariantCulture, "{0}:{1:00}:{2:00}", hours, minutes, seconds)
            : string.Format(CultureInfo.InvariantCulture, "{0}:{1:00}", minutes, seconds);
        var metadata = new List<string>
        {
            $"Type: {typeName(recording)}",
            $"Duration: {duration}",
            $"Date: {LibraryJson.FormatDate(recording.CreatedAt)}",
        };
        if (!string.IsNullOrEmpty(recording.Description))
        {
            metadata.Add($"Description: {recording.Description}");
        }

        if (recording.RemoteSource?.CanonicalUrl is { } sourceUrl)
        {
            metadata.Add($"Source URL: {sourceUrl}");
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
                if (version.Kind == TranscriptVersion.VersionKind.Translation
                    && version.SourceLanguageCode is { } from && version.TargetLanguageCode is { } to)
                {
                    heading += $" · {from} → {to}";
                }

                var details = new List<string> { $"Processed: {LibraryJson.FormatDate(version.CreatedAt)}" };
                if (version.Provider is { } provider)
                {
                    details.Add($"Provider: {provider}");
                }

                if (version.ModelIdentifier is { } model)
                {
                    details.Add($"Model: {model}");
                }

                return $"### {heading}\n\n{string.Join("\n", details)}\n\n{version.DisplayText}";
            }));
        return $"## {title(recording)}\n\n{string.Join("\n", metadata)}\n\n{history}";
    }

    // Mac localizedCaseInsensitiveContains.
    private static bool Contains(string value, string query) =>
        CultureInfo.CurrentCulture.CompareInfo.IndexOf(value, query, CompareOptions.IgnoreCase) >= 0;
}
