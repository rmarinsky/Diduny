using Diduny.Win.Core.Batches;
using Diduny.Win.Core.Library;
using Diduny.Win.Core.Logging;
using Microsoft.UI.Dispatching;

namespace Diduny.Win.Main.Pages.Batches;

/// <summary>
/// P9 integration: the batch UI's <see cref="IBatchLibrary"/> on S1's <see cref="TranscriptionBatchStorage"/>
/// (<c>transcription_batches.json</c>) and the recordings library's batch delete (spec 14 sections 1.4, 10.2, 13).
/// No logic of its own: the group rules are S1's ports (<see cref="RecordingsGroupAction"/>,
/// <see cref="RecordingsGroupName"/>). <see cref="Changed"/> is raised on the UI thread.
/// </summary>
public sealed class StorageBatchLibrary : IBatchLibrary
{
    private readonly TranscriptionBatchStorage storage;
    private readonly RecordingsLibrary library;
    private readonly Func<IReadOnlyList<Recording>, string> groupName;

    /// <param name="groupName">Port of: RecordingsGroupName.defaultName of the parts (the calendar title first).</param>
    public StorageBatchLibrary(TranscriptionBatchStorage storage, RecordingsLibrary library, DispatcherQueue dispatcher, Func<IReadOnlyList<Recording>, string> groupName)
    {
        this.storage = storage;
        this.library = library;
        this.groupName = groupName;
        storage.Changed += () =>
        {
            if (dispatcher.HasThreadAccess)
            {
                Changed?.Invoke();
            }
            else
            {
                dispatcher.TryEnqueue(() => Changed?.Invoke());
            }
        };
    }

    public event Action? Changed;

    public IReadOnlyList<TranscriptionBatch> Batches => storage.Batches;

    public string? LoadErrorMessage => storage.LoadErrorMessage;

    public void UpdateDetails(Guid batchId, string name, string description) => storage.Update(batchId, name, description);

    public async Task<bool> DeleteBatchAsync(Guid batchId)
    {
        if (storage.Batches.FirstOrDefault(b => b.Id == batchId) is not { } batch)
        {
            return false;
        }

        var deleted = await library.DeleteBatchAsync(batch).ConfigureAwait(true);
        Log.Ui.Info($"batch delete batch={batchId} rows={batch.RecordingIds.Count} ok={deleted}");
        return deleted;
    }

    public GroupChoice GroupAction(IReadOnlyList<Guid> selected)
    {
        var action = RecordingsGroupAction.Make(selected, RecordingsGroupAction.Groups(storage.Batches));
        return action.Kind switch
        {
            RecordingsGroupActionKind.Show => new GroupChoice(GroupChoiceKind.Show, action.GroupId),
            RecordingsGroupActionKind.Add => new GroupChoice(GroupChoiceKind.Add, action.GroupId, action.Adding),
            RecordingsGroupActionKind.DifferentGroups => new GroupChoice(GroupChoiceKind.DifferentGroups),
            _ => new GroupChoice(GroupChoiceKind.Create),
        };
    }

    public TranscriptionBatch CreateGroup(IReadOnlyList<Guid> recordingIds)
    {
        var members = recordingIds.ToHashSet();
        var parts = library.Items.Where(r => members.Contains(r.Id)).ToList();
        return storage.CreateRecordingGroup(groupName(parts), recordingIds);
    }

    public void AddToGroup(Guid groupId, IReadOnlyList<Guid> recordingIds) => storage.AddToRecordingGroup(recordingIds, groupId);

    public void ReplaceRecordingIds(Guid groupId, IReadOnlyList<Guid> recordingIds) => storage.ReplaceRecordingIds(recordingIds, groupId);

    public void Ungroup(Guid groupId) => storage.Ungroup(groupId);

    public void RestoreGroup(TranscriptionBatch group) => storage.RestoreGroup(group);
}
