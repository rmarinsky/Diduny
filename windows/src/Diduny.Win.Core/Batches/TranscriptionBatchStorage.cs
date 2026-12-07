using System.Globalization;
using System.Text.Json;
using Diduny.Win.Core.Library;
using Diduny.Win.Core.Logging;
using Diduny.Win.Core.Settings;

namespace Diduny.Win.Core.Batches;

// Port of: TranscriptionBatchStorage.StorageError (Diduny/Core/Storage/TranscriptionBatchStorage.swift)
public enum BatchStorageError
{
    BatchNotFound,
    MembershipClosed,
    UnreadableMetadata,
}

public sealed class BatchStorageException(BatchStorageError error, string message) : Exception(message)
{
    public BatchStorageError Error { get; } = error;
}

// Port of: FileTranscriptionBatchPersisting (Diduny/Core/Services/FileTranscriptionBatchService.swift)
/// <summary>What the batch service saves. Every call throws when the save failed.</summary>
public interface IBatchPersistence
{
    Guid CreateBatch(string name, string description, IReadOnlyList<Guid> recordingIds);

    void AddRecordingIds(IReadOnlyList<Guid> recordingIds, Guid batchId);

    void ReplaceRecordingIds(IReadOnlyList<Guid> recordingIds, Guid batchId);

    void ReplaceWorkItems(IReadOnlyList<BatchTranscriptionItem> items, Guid batchId);

    void ReopenBatch(Guid batchId);

    void CloseBatch(Guid batchId);
}

// Port of: TranscriptionBatchStorage (Diduny/Core/Storage/TranscriptionBatchStorage.swift)
/// <summary>
/// <c>transcription_batches.json</c> (spec 14 section 1): batches and groups, newest first. Every mutation saves at
/// once; a failed save puts the old list back and throws. Thread-safe: the batch service (UI thread) and the library
/// delete (library queue) both change it.
/// </summary>
public sealed class TranscriptionBatchStorage : IBatchPersistence
{
    public const string FileName = "transcription_batches.json";

    private readonly object gate = new();
    private readonly AppPaths paths;
    private readonly BatchText text;
    private readonly CultureInfo? culture;
    private readonly string metadataPath;
    private List<TranscriptionBatch> batches;

    /// <param name="culture">The culture of default batch names: the app's UI language. Null = the current culture.</param>
    public TranscriptionBatchStorage(AppPaths paths, BatchText? text = null, CultureInfo? culture = null)
    {
        ArgumentNullException.ThrowIfNull(paths);
        this.paths = paths;
        this.text = text ?? BatchText.English;
        this.culture = culture;
        metadataPath = Path.Combine(paths.Root, FileName);
        batches = [];
        try
        {
            Directory.CreateDirectory(paths.Root);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            LoadErrorMessage = "Diduny couldn't access batch storage.";
            Log.App.Error($"Batch storage unavailable: {Log.Error(ex)}");
            return;
        }

        if (!File.Exists(metadataPath) && !Directory.Exists(metadataPath))
        {
            return;
        }

        byte[] data;
        try
        {
            data = File.ReadAllBytes(metadataPath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            LoadErrorMessage = $"Diduny couldn't read batches. The original data remains at {metadataPath}.";
            Log.App.Error($"Failed to read batches: {Log.Error(ex)}");
            return;
        }

        try
        {
            batches = LibraryJson.Deserialize<List<TranscriptionBatch>>(data) ?? throw new JsonException("null");
        }
        catch (JsonException ex)
        {
            LoadErrorMessage = $"Diduny couldn't load batches. The original data remains at {metadataPath}.";
            Log.App.Error($"Failed to decode batches: {Log.Error(ex)}");
            return;
        }

        batches = [.. batches.OrderByDescending(b => b.CreatedAt)];
    }

    /// <summary>Fires after each saved change, on the thread that made it.</summary>
    public event Action? Changed;

    public IReadOnlyList<TranscriptionBatch> Batches
    {
        get
        {
            lock (gate)
            {
                return [.. batches];
            }
        }
    }

    /// <summary>Set when the file exists but could not be read; nothing is written then.</summary>
    public string? LoadErrorMessage { get; }

    public TranscriptionBatch Create(string name, string description, IReadOnlyList<Guid> recordingIds, DateTimeOffset? createdAt = null)
    {
        var date = WholeSeconds(createdAt ?? DateTimeOffset.UtcNow);
        var trimmed = (name ?? string.Empty).Trim();
        var batch = new TranscriptionBatch
        {
            Id = Guid.NewGuid(),
            Name = trimmed.Length == 0 ? DefaultNameFor(date) : trimmed,
            Description = (description ?? string.Empty).Trim(),
            CreatedAt = date,
            RecordingIds = Unique(recordingIds),
        };
        MutateAndSave(list => list.Insert(0, batch));
        return batch;
    }

    /// <summary>Groups existing recordings without touching them (Recordings "Group").</summary>
    public TranscriptionBatch CreateRecordingGroup(string name, IReadOnlyList<Guid> recordingIds, DateTimeOffset? createdAt = null)
    {
        var date = WholeSeconds(createdAt ?? DateTimeOffset.UtcNow);
        var group = new TranscriptionBatch
        {
            Id = Guid.NewGuid(),
            Name = string.IsNullOrWhiteSpace(name) ? DefaultNameFor(date) : name,
            CreatedAt = date,
            IsProcessingClosed = true,
            RecordingIds = Unique(recordingIds),
            IsRecordingGroup = true,
        };
        MutateAndSave(list => list.Insert(0, group));
        return group;
    }

    /// <summary>Adds recordings to a group. A recording that is already in another group stays there.</summary>
    public void AddToRecordingGroup(IReadOnlyList<Guid> recordingIds, Guid groupId)
    {
        MutateAndSave(list =>
        {
            var index = list.FindIndex(b => b.Id == groupId && b.IsRecordingGroup == true);
            if (index < 0)
            {
                throw NotFound();
            }

            var taken = list.Where(b => b.IsRecordingGroup == true && b.Id != groupId).SelectMany(b => b.RecordingIds).ToHashSet();
            list[index] = list[index] with { RecordingIds = Unique([.. list[index].RecordingIds, .. recordingIds.Where(id => !taken.Contains(id))]) };
        });
    }

    /// <summary>Removes only the group entry. Never deletes a recording, never touches other batches or files.</summary>
    public void Ungroup(Guid batchId) => MutateAndSave(list =>
    {
        if (!list.Any(b => b.Id == batchId && b.IsRecordingGroup == true))
        {
            throw NotFound();
        }

        list.RemoveAll(b => b.Id == batchId);
    });

    /// <summary>Puts a group back after "Ungroup" is undone.</summary>
    public void RestoreGroup(TranscriptionBatch group)
    {
        ArgumentNullException.ThrowIfNull(group);
        lock (gate)
        {
            if (group.IsRecordingGroup != true || batches.Any(b => b.Id == group.Id))
            {
                return;
            }

            MutateAndSave(list => list.Insert(0, group));
        }
    }

    public void Update(Guid batchId, string name, string description) => MutateAndSave(list =>
    {
        var index = IndexOrThrow(list, batchId);
        var trimmed = (name ?? string.Empty).Trim();
        list[index] = list[index] with
        {
            Name = trimmed.Length == 0 ? DefaultNameFor(list[index].CreatedAt) : trimmed,
            Description = (description ?? string.Empty).Trim(),
        };
    });

    public void AddRecordingIds(IReadOnlyList<Guid> recordingIds, Guid batchId) => MutateAndSave(list =>
    {
        var index = IndexOrThrow(list, batchId);
        if (list[index].IsProcessingClosed)
        {
            throw new BatchStorageException(BatchStorageError.MembershipClosed, text.MembershipClosed);
        }

        list[index] = list[index] with { RecordingIds = Unique([.. list[index].RecordingIds, .. recordingIds]) };
    });

    public void ReplaceRecordingIds(IReadOnlyList<Guid> recordingIds, Guid batchId) => MutateAndSave(list =>
    {
        var index = IndexOrThrow(list, batchId);
        list[index] = list[index] with { RecordingIds = Unique(recordingIds) };
    });

    public void ReplaceWorkItems(IReadOnlyList<BatchTranscriptionItem> items, Guid batchId) => MutateAndSave(list =>
    {
        var index = IndexOrThrow(list, batchId);
        list[index] = list[index] with { WorkItems = [.. items] };
    });

    public void Reopen(Guid batchId) => MutateAndSave(list =>
    {
        var index = IndexOrThrow(list, batchId);
        list[index] = list[index] with { IsProcessingClosed = false };
    });

    public void Close(Guid batchId) => MutateAndSave(list =>
    {
        var index = IndexOrThrow(list, batchId);
        list[index] = list[index] with { IsProcessingClosed = true };
    });

    Guid IBatchPersistence.CreateBatch(string name, string description, IReadOnlyList<Guid> recordingIds) =>
        Create(name, description, recordingIds).Id;

    void IBatchPersistence.ReopenBatch(Guid batchId) => Reopen(batchId);

    void IBatchPersistence.CloseBatch(Guid batchId) => Close(batchId);

    /// <summary>Removes the ids from every batch and group, with the work items of those rows. Returns the removed items.</summary>
    public IReadOnlyList<BatchTranscriptionItem> RemoveRecordingReferences(
        IReadOnlySet<Guid> ids, bool allowDuringRecordingRecovery = false, bool deferDownloadedArtifactRemoval = false)
    {
        ArgumentNullException.ThrowIfNull(ids);
        if (ids.Count == 0)
        {
            return [];
        }

        List<BatchTranscriptionItem> removed;
        lock (gate)
        {
            removed = [.. batches.SelectMany(b => b.WorkItems ?? []).Where(i => i.RecordingId is { } id && ids.Contains(id))];
            removed.ForEach(ValidateDownloadedArtifact);
            MutateAndSave(
                list =>
                {
                    for (var i = 0; i < list.Count; i++)
                    {
                        list[i] = list[i] with
                        {
                            RecordingIds = [.. list[i].RecordingIds.Where(id => !ids.Contains(id))],
                            WorkItems = list[i].WorkItems is { } work ? [.. work.Where(item => item.RecordingId is not { } id || !ids.Contains(id))] : null,
                        };
                    }
                },
                allowDuringRecordingRecovery);
        }

        if (!deferDownloadedArtifactRemoval)
        {
            RemoveDownloadedArtifacts(removed);
        }

        return removed;
    }

    public void RestoreSnapshot(IReadOnlyList<TranscriptionBatch> snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        MutateAndSave(
            list =>
            {
                list.Clear();
                list.AddRange(snapshot);
            },
            allowDuringRecordingRecovery: true);
    }

    /// <summary>Removes the batch, and its rows from every other batch. Returns the affected row ids and removed items.</summary>
    public (IReadOnlySet<Guid> RecordingIds, IReadOnlyList<BatchTranscriptionItem> RemovedItems) Delete(
        Guid batchId, bool allowDuringRecordingRecovery = false, bool deferDownloadedArtifactRemoval = false)
    {
        HashSet<Guid> affected;
        List<BatchTranscriptionItem> removed;
        lock (gate)
        {
            var batch = batches.FirstOrDefault(b => b.Id == batchId) ?? throw NotFound();
            affected = [.. batch.RecordingIds];
            removed = [.. batches.SelectMany(candidate => (candidate.WorkItems ?? [])
                .Where(item => candidate.Id == batchId || (item.RecordingId is { } id && affected.Contains(id))))];
            removed.ForEach(ValidateDownloadedArtifact);
            MutateAndSave(
                list =>
                {
                    list.RemoveAll(b => b.Id == batchId);
                    for (var i = 0; i < list.Count; i++)
                    {
                        list[i] = list[i] with
                        {
                            RecordingIds = [.. list[i].RecordingIds.Where(id => !affected.Contains(id))],
                            WorkItems = list[i].WorkItems is { } work ? [.. work.Where(item => item.RecordingId is not { } id || !affected.Contains(id))] : null,
                        };
                    }
                },
                allowDuringRecordingRecovery);
        }

        if (!deferDownloadedArtifactRemoval)
        {
            RemoveDownloadedArtifacts(removed);
        }

        return (affected, removed);
    }

    public bool RemoveDownloadedArtifacts(IEnumerable<BatchTranscriptionItem> items) =>
        RemoveDownloadedArtifacts([.. items.Select(i => i.DownloadedAudioUrl).OfType<Uri>().Select(ArtifactPath)]);

    /// <summary>Deletes checkpoint files inside the temp root, and their folder when it is left empty. True when all are gone.</summary>
    public static bool RemoveDownloadedArtifacts(IReadOnlyList<string> artifactPaths)
    {
        ArgumentNullException.ThrowIfNull(artifactPaths);
        if (!artifactPaths.All(IsValidDownloadedArtifactPath))
        {
            return false;
        }

        foreach (var path in artifactPaths)
        {
            try
            {
                RemoveDownloadedArtifact(path);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Log.App.Error($"Failed to clean downloaded batch artifact: {Log.Error(ex)}");
            }
        }

        return artifactPaths.All(p => !File.Exists(p) && !Directory.Exists(p));
    }

    /// <summary>The local path of a checkpoint URL (<c>file:///…</c>).</summary>
    public static string ArtifactPath(Uri url)
    {
        ArgumentNullException.ThrowIfNull(url);
        return url.IsAbsoluteUri && url.IsFile ? Path.GetFullPath(url.LocalPath) : url.OriginalString;
    }

    /// <summary>Only paths inside the temp root may be deleted (spec 14 section 1.4).</summary>
    public static bool IsValidDownloadedArtifactPath(string path)
    {
        if (string.IsNullOrEmpty(path) || !Path.IsPathFullyQualified(path))
        {
            return false;
        }

        try
        {
            return Path.GetFullPath(path).StartsWith(TemporaryRoot, StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return false;
        }
    }

    private static string TemporaryRoot
    {
        get
        {
            var root = Path.GetFullPath(Path.GetTempPath());
            return root.EndsWith(Path.DirectorySeparatorChar) ? root : root + Path.DirectorySeparatorChar;
        }
    }

    private static void RemoveDownloadedArtifact(string path)
    {
        var full = Path.GetFullPath(path);
        if (File.Exists(full))
        {
            File.Delete(full);
        }

        var parent = Path.GetDirectoryName(full);
        if (parent is null || !(parent + Path.DirectorySeparatorChar).StartsWith(TemporaryRoot, StringComparison.OrdinalIgnoreCase)
            || string.Equals(parent + Path.DirectorySeparatorChar, TemporaryRoot, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        try
        {
            if (Directory.Exists(parent) && !Directory.EnumerateFileSystemEntries(parent).Any())
            {
                Directory.Delete(parent);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    private static void ValidateDownloadedArtifact(BatchTranscriptionItem item)
    {
        if (item.DownloadedAudioUrl is { } url && !IsValidDownloadedArtifactPath(ArtifactPath(url)))
        {
            throw new UnauthorizedAccessException("Downloaded artifact outside the temp root.");
        }
    }

    private void MutateAndSave(Action<List<TranscriptionBatch>> mutation, bool allowDuringRecordingRecovery = false)
    {
        lock (gate)
        {
            if (!allowDuringRecordingRecovery && !RecordingsLibraryStorage.AllowsMutations(paths))
            {
                throw Unreadable();
            }

            // The change is made on a copy: a failed save leaves the old list in place.
            var next = batches.ToList();
            mutation(next);
            if (LoadErrorMessage is not null)
            {
                throw Unreadable();
            }

            AtomicFile.WriteAllBytes(metadataPath, LibraryJson.Serialize(next));
            batches = next;
        }

        Changed?.Invoke();
    }

    private int IndexOrThrow(List<TranscriptionBatch> list, Guid batchId)
    {
        var index = list.FindIndex(b => b.Id == batchId);
        return index >= 0 ? index : throw NotFound();
    }

    private BatchStorageException NotFound() => new(BatchStorageError.BatchNotFound, text.NotFound);

    private BatchStorageException Unreadable() => new(BatchStorageError.UnreadableMetadata, text.Unreadable);

    /// <summary>The file keeps whole seconds; the in-memory batch matches what a reload reads.</summary>
    private static DateTimeOffset WholeSeconds(DateTimeOffset date) =>
        new(date.UtcTicks - (date.UtcTicks % TimeSpan.TicksPerSecond), TimeSpan.Zero);

    private static List<Guid> Unique(IEnumerable<Guid> ids) => [.. ids.Distinct()];

    /// <summary>"Batch — Nov 14, 2023, 22:13" in the current culture and local time.</summary>
    public static string DefaultName(DateTimeOffset date) => DefaultName(date, CultureInfo.CurrentCulture, BatchText.English);

    /// <summary>
    /// Port of: TranscriptionBatchStorage.defaultName(for:). The Mac formats with the system locale and an English
    /// "Batch —"; Windows uses the app's UI language for both (uk: "Пакет — груд. 7, 2026, 10:00").
    /// </summary>
    public static string DefaultName(DateTimeOffset date, CultureInfo culture, BatchText text)
    {
        ArgumentNullException.ThrowIfNull(culture);
        ArgumentNullException.ThrowIfNull(text);
        return string.Format(culture, text.DefaultNameFormat, date.ToLocalTime().ToString("MMM d, yyyy, HH:mm", culture));
    }

    private string DefaultNameFor(DateTimeOffset date) => DefaultName(date, culture ?? CultureInfo.CurrentCulture, text);
}
