using System.Globalization;
using Diduny.Win.Core.Batches;

namespace Diduny.Win.Main.Pages.Batches;

/// <summary>
/// P9 S3 stand-in for S1's <c>TranscriptionBatchStorage</c> and group operations: the same rules, in memory, not saved.
/// Demo only (<c>--main-demo</c>); the app uses <see cref="StorageBatchLibrary"/>.
/// </summary>
public sealed class InMemoryBatchLibrary(Func<IReadOnlyList<Guid>, string>? groupName = null, Func<IReadOnlyList<Guid>, Task<bool>>? deleteRecordings = null)
    : IBatchLibrary
{
    private readonly List<TranscriptionBatch> batches = [];

    public event Action? Changed;

    public IReadOnlyList<TranscriptionBatch> Batches => [.. batches.OrderByDescending(b => b.CreatedAt)];

    public string? LoadErrorMessage { get; set; }

    /// <summary>Port of: TranscriptionBatchStorage.create. Empty name: "Batch — MMM d, yyyy, HH:mm" in the current locale.</summary>
    public TranscriptionBatch Create(string name, string description, IReadOnlyList<Guid> recordingIds, bool closed = false)
    {
        var batch = new TranscriptionBatch
        {
            Id = Guid.NewGuid(),
            Name = string.IsNullOrWhiteSpace(name) ? DefaultName(DateTimeOffset.Now) : name.Trim(),
            Description = description.Trim(),
            CreatedAt = DateTimeOffset.Now,
            IsProcessingClosed = closed,
            RecordingIds = [.. recordingIds.Distinct()],
        };
        batches.Insert(0, batch);
        Changed?.Invoke();
        return batch;
    }

    public static string DefaultName(DateTimeOffset at) =>
        "Batch — " + at.ToLocalTime().ToString("MMM d, yyyy, HH:mm", CultureInfo.CurrentCulture);

    public void Update(Guid id, Func<TranscriptionBatch, TranscriptionBatch> change)
    {
        var index = batches.FindIndex(b => b.Id == id);
        if (index < 0)
        {
            throw new InvalidOperationException("Batch not found.");
        }

        batches[index] = change(batches[index]);
        Changed?.Invoke();
    }

    public void UpdateDetails(Guid batchId, string name, string description) => Update(batchId, b => b with
    {
        Name = string.IsNullOrWhiteSpace(name) ? DefaultName(b.CreatedAt) : name.Trim(),
        Description = description.Trim(),
    });

    public async Task<bool> DeleteBatchAsync(Guid batchId)
    {
        if (batches.FirstOrDefault(b => b.Id == batchId) is not { } batch)
        {
            return false;
        }

        if (deleteRecordings is not null && batch.RecordingIds.Count > 0 && !await deleteRecordings(batch.RecordingIds))
        {
            return false;
        }

        batches.Remove(batch);
        RemoveRecordingReferences(batch.RecordingIds);
        return true;
    }

    /// <summary>Port of: removeRecordingReferences: deleted rows leave every batch and group.</summary>
    public void RemoveRecordingReferences(IReadOnlyCollection<Guid> ids)
    {
        for (var i = 0; i < batches.Count; i++)
        {
            batches[i] = batches[i] with { RecordingIds = [.. batches[i].RecordingIds.Where(id => !ids.Contains(id))] };
        }

        Changed?.Invoke();
    }

    private IEnumerable<TranscriptionBatch> Groups => batches.Where(b => b.IsRecordingGroup == true);

    // Port of: RecordingsGroupAction.make (Diduny/Features/RecordingsLibrary/RecordingsGroups.swift)
    public GroupChoice GroupAction(IReadOnlyList<Guid> selected)
    {
        var touched = Groups.Where(g => selected.Any(g.RecordingIds.Contains)).ToList();
        if (touched.Count == 0)
        {
            return new GroupChoice(GroupChoiceKind.Create);
        }

        if (touched.Count > 1)
        {
            return new GroupChoice(GroupChoiceKind.DifferentGroups);
        }

        var group = touched[0];
        var loose = selected.Where(id => !group.RecordingIds.Contains(id)).ToList();
        return loose.Count == 0 ? new GroupChoice(GroupChoiceKind.Show, group.Id) : new GroupChoice(GroupChoiceKind.Add, group.Id, loose);
    }

    public TranscriptionBatch CreateGroup(IReadOnlyList<Guid> recordingIds)
    {
        var group = Create(groupName?.Invoke(recordingIds) ?? DefaultName(DateTimeOffset.Now), string.Empty, recordingIds, closed: true) with
        {
            IsRecordingGroup = true,
        };
        batches[0] = group;
        Changed?.Invoke();
        return group;
    }

    public void AddToGroup(Guid groupId, IReadOnlyList<Guid> recordingIds)
    {
        var elsewhere = Groups.Where(g => g.Id != groupId).SelectMany(g => g.RecordingIds).ToHashSet();
        Update(groupId, g => g with { RecordingIds = [.. g.RecordingIds.Concat(recordingIds.Where(id => !elsewhere.Contains(id))).Distinct()] });
    }

    public void ReplaceRecordingIds(Guid groupId, IReadOnlyList<Guid> recordingIds) => Update(groupId, g => g with { RecordingIds = recordingIds });

    public void Ungroup(Guid groupId)
    {
        if (batches.RemoveAll(b => b.Id == groupId && b.IsRecordingGroup == true) == 0)
        {
            throw new InvalidOperationException("Batch not found.");
        }

        Changed?.Invoke();
    }

    public void RestoreGroup(TranscriptionBatch group)
    {
        if (batches.All(b => b.Id != group.Id))
        {
            batches.Add(group);
            Changed?.Invoke();
        }
    }
}
