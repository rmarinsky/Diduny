using Diduny.Win.Core.Batches;

namespace Diduny.Win.Core.Presentation.Batches;

/// <summary>One row of the Recordings list: a recording, or a group made with "Create group" and its parts.</summary>
/// <param name="Recording">Set for a recording row.</param>
/// <param name="GroupName">A flat (searched or filtered) list names the group a recording is in.</param>
/// <param name="Group">Set for a group row.</param>
/// <param name="Parts">The group's parts in time order: "Part 1" is the first.</param>
public sealed record RecordingsListRow<T>(T? Recording, string? GroupName, TranscriptionBatch? Group, IReadOnlyList<T> Parts)
    where T : class;

// Port of: RecordingsListRow.rows (Diduny/Features/RecordingsLibrary/RecordingsGroups.swift)
public static class RecordingsListRows
{
    /// <summary>
    /// <paramref name="recordings"/> keeps its order; a group row stands where its first part was. <paramref name="flat"/>
    /// (search or a filter is on): every recording is its own row, so a match is never hidden in a group. Only batches
    /// with <c>isRecordingGroup</c> are groups; a recording is in the first group that lists it.
    /// </summary>
    public static IReadOnlyList<RecordingsListRow<T>> Rows<T>(
        IReadOnlyList<T> recordings,
        Func<T, Guid> id,
        Func<T, DateTimeOffset> createdAt,
        IEnumerable<TranscriptionBatch> batches,
        bool flat)
        where T : class
    {
        var groupOf = new Dictionary<Guid, TranscriptionBatch>();
        foreach (var group in batches.Where(b => b.IsRecordingGroup == true))
        {
            foreach (var member in group.RecordingIds)
            {
                groupOf.TryAdd(member, group);
            }
        }

        if (flat)
        {
            return [.. recordings.Select(r => new RecordingsListRow<T>(r, groupOf.GetValueOrDefault(id(r))?.Name, null, []))];
        }

        var parts = recordings.Where(r => groupOf.ContainsKey(id(r)))
            .GroupBy(r => groupOf[id(r)].Id)
            .ToDictionary(g => g.Key, g => (IReadOnlyList<T>)[.. g.OrderBy(createdAt)]);
        var rows = new List<RecordingsListRow<T>>();
        foreach (var recording in recordings)
        {
            if (!groupOf.TryGetValue(id(recording), out var group))
            {
                rows.Add(new RecordingsListRow<T>(recording, null, null, []));
                continue;
            }

            if (parts.TryGetValue(group.Id, out var groupParts) && id(groupParts[0]) == id(recording))
            {
                rows.Add(new RecordingsListRow<T>(null, null, group, groupParts));
            }
        }

        return rows;
    }
}
