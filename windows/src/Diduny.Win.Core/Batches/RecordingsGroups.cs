using System.Globalization;
using Diduny.Win.Core.Library;
using Diduny.Win.Core.Library.Day;

namespace Diduny.Win.Core.Batches;

// Port of: RecordingsListRow (Diduny/Features/RecordingsLibrary/RecordingsGroups.swift)
/// <summary>A row of the List. A group made with "Group" is one row with its parts under it.</summary>
public abstract record RecordingsListRow
{
    private RecordingsListRow()
    {
    }

    public abstract string Id { get; }

    /// <summary>One recording. <paramref name="GroupName"/> is set only in a searched or filtered list, where the parts
    /// of a group stay single rows.</summary>
    public sealed record RecordingRow(Recording Recording, string? GroupName) : RecordingsListRow
    {
        public override string Id => Recording.Id.ToString().ToUpperInvariant();
    }

    /// <summary>A group; parts in time order: "Part 1" is the first.</summary>
    public sealed record GroupRow(RecordingsDayGroupInput Group, IReadOnlyList<Recording> Parts) : RecordingsListRow
    {
        public override string Id => "group:" + Group.Id.ToString().ToUpperInvariant();
    }

    /// <summary>
    /// <paramref name="recordings"/> keeps its order. The group row stands where its first part was. <paramref name="flat"/>
    /// (search or a filter is on): every recording is its own row, so a match is never hidden in a group.
    /// </summary>
    public static IReadOnlyList<RecordingsListRow> Rows(IReadOnlyList<Recording> recordings, IReadOnlyList<RecordingsDayGroupInput> groups, bool flat)
    {
        ArgumentNullException.ThrowIfNull(recordings);
        ArgumentNullException.ThrowIfNull(groups);
        var groupOf = new Dictionary<Guid, RecordingsDayGroupInput>();
        foreach (var group in groups)
        {
            foreach (var id in group.RecordingIds)
            {
                groupOf.TryAdd(id, group);
            }
        }

        if (flat)
        {
            return [.. recordings.Select(r => new RecordingRow(r, groupOf.GetValueOrDefault(r.Id)?.Name))];
        }

        var parts = recordings
            .Where(r => groupOf.ContainsKey(r.Id))
            .GroupBy(r => groupOf[r.Id].Id)
            .ToDictionary(g => g.Key, g => (IReadOnlyList<Recording>)[.. g.OrderBy(r => r.CreatedAt)]);
        var rows = new List<RecordingsListRow>();
        foreach (var recording in recordings)
        {
            if (!groupOf.TryGetValue(recording.Id, out var group))
            {
                rows.Add(new RecordingRow(recording, null));
            }
            else if (parts.TryGetValue(group.Id, out var groupParts) && groupParts[0].Id == recording.Id)
            {
                rows.Add(new GroupRow(group, groupParts));
            }
        }

        return rows;
    }
}

public enum RecordingsGroupActionKind
{
    /// <summary>No selected recording is in a group.</summary>
    Create,

    /// <summary>Every selected recording is in this one group.</summary>
    Show,

    /// <summary>Some are in this one group; <see cref="RecordingsGroupAction.Adding"/> are in no group.</summary>
    Add,

    /// <summary>The selection has recordings of two or more groups. Groups are not merged.</summary>
    DifferentGroups,
}

// Port of: RecordingsGroupAction (Diduny/Features/RecordingsLibrary/RecordingsGroups.swift)
/// <summary>What the group button does with the selected recordings. A recording is in one group at most.</summary>
public sealed record RecordingsGroupAction(RecordingsGroupActionKind Kind, Guid? GroupId = null, IReadOnlyList<Guid>? Adding = null)
{
    public static readonly RecordingsGroupAction Create = new(RecordingsGroupActionKind.Create);

    public static readonly RecordingsGroupAction DifferentGroups = new(RecordingsGroupActionKind.DifferentGroups);

    public static RecordingsGroupAction Make(IReadOnlyList<Guid> selected, IReadOnlyList<RecordingsDayGroupInput> groups)
    {
        ArgumentNullException.ThrowIfNull(selected);
        ArgumentNullException.ThrowIfNull(groups);
        var touched = groups.Where(g => selected.Any(g.RecordingIds.Contains)).ToList();
        if (touched.Count == 0)
        {
            return Create;
        }

        if (touched.Count != 1)
        {
            return DifferentGroups;
        }

        var group = touched[0];
        var loose = selected.Where(id => !group.RecordingIds.Contains(id)).ToList();
        return loose.Count == 0
            ? new(RecordingsGroupActionKind.Show, group.Id)
            : new(RecordingsGroupActionKind.Add, group.Id, loose);
    }

    /// <summary>The groups of the List: the stored batches marked as groups (Mac <c>recordingGroups</c>).</summary>
    public static IReadOnlyList<RecordingsDayGroupInput> Groups(IEnumerable<TranscriptionBatch> batches)
    {
        ArgumentNullException.ThrowIfNull(batches);
        return [.. batches.Where(b => b.IsRecordingGroup == true).Select(b => new RecordingsDayGroupInput(b.Id, b.Name, b.RecordingIds))];
    }
}

// Port of: RecordingsGroupName (Diduny/Features/RecordingsLibrary/RecordingsGroups.swift)
public static class RecordingsGroupName
{
    /// <summary>
    /// The calendar meeting title when a part has one; otherwise the type, date and start time of the first part
    /// ("Dictation, Dec 3, 12:49 PM"; uk: "Диктування, 3 груд., 12:49"). <paramref name="typeName"/> is the
    /// localized type (Mac <c>libraryDisplayName</c>); default the English one.
    /// </summary>
    public static string DefaultName(
        IReadOnlyList<Recording> parts,
        CultureInfo? culture = null,
        TimeZoneInfo? timeZone = null,
        Func<Recording, string>? typeName = null)
    {
        ArgumentNullException.ThrowIfNull(parts);
        if (parts.Select(p => p.CalendarMeeting?.Title).FirstOrDefault(t => t is not null) is { } title)
        {
            return title;
        }

        if (parts.Count == 0)
        {
            return string.Empty;
        }

        culture ??= CultureInfo.CurrentCulture;
        var first = parts.MinBy(p => p.CreatedAt)!;
        var local = TimeZoneInfo.ConvertTime(first.CreatedAt, timeZone ?? TimeZoneInfo.Local);
        var format = culture.DateTimeFormat;
        var dayMonth = format.MonthDayPattern.Replace("MMMM", "MMM", StringComparison.Ordinal);
        return string.Join(", ", (typeName ?? TranscriptionBatchExtensions.EnglishTypeName)(first), local.ToString(dayMonth, culture), local.ToString(format.ShortTimePattern, culture));
    }
}
