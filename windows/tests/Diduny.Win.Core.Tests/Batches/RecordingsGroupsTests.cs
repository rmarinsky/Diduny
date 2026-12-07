using System.Globalization;
using Diduny.Win.Core.Batches;
using Diduny.Win.Core.Calendar;
using Diduny.Win.Core.Library;
using Diduny.Win.Core.Library.Day;
using Diduny.Win.Core.Settings;
using Xunit;

namespace Diduny.Win.Core.Tests.Batches;

// Port of: RecordingsGroupsTests (DidunyTests/RecordingsGroupsTests.swift). The presentation test is in P7 (Windows
// RecordingsPresentation); the SwiftUI result-buttons layout test has no Core counterpart.
public sealed class RecordingsGroupsTests
{
    private static readonly TimeZoneInfo Kyiv = TimeZoneInfo.FindSystemTimeZoneById("Europe/Kyiv");

    private static DateTimeOffset At(int hour, int minute)
    {
        var local = new DateTime(2026, 12, 3, hour, minute, 0, DateTimeKind.Unspecified);
        return new DateTimeOffset(local, Kyiv.GetUtcOffset(local));
    }

    private static Recording Voice(int hour, int minute) => new()
    {
        Id = Guid.NewGuid(),
        CreatedAt = At(hour, minute),
        Type = RecordingType.Voice,
        AudioFileName = "a.wav",
        DurationSeconds = 60,
        FileSizeBytes = 1,
        Status = ProcessingStatus.Transcribed,
        TranscriptionText = "text",
    };

    private static RecordingsDayGroupInput Group(string name, params Recording[] members) =>
        new(Guid.NewGuid(), name, [.. members.Select(m => m.Id)]);

    /// <summary>Rows as text: groups and lists compare by reference in C# records.</summary>
    private static IReadOnlyList<string> Describe(IReadOnlyList<RecordingsListRow> rows) => [.. rows.Select(row => row switch
    {
        RecordingsListRow.RecordingRow r => $"recording {r.Recording.Id} {r.GroupName}",
        RecordingsListRow.GroupRow g => $"group {g.Group.Id} {string.Join(",", g.Parts.Select(p => p.Id))}",
        _ => "?",
    })];

    // MARK: List rows

    [Fact]
    public void Group_is_one_row_at_its_first_part_and_parts_are_not_repeated()
    {
        Recording newest = Voice(13, 20), third = Voice(13, 4), second = Voice(12, 50), first = Voice(12, 49), old = Voice(9, 0);
        var made = Group("Campaign", second, third, first);

        // The List is newest first.
        var rows = RecordingsListRow.Rows([newest, third, second, first, old], [made], flat: false);

        Assert.Equal(
            Describe([
                new RecordingsListRow.RecordingRow(newest, null),
                new RecordingsListRow.GroupRow(made, [first, second, third]),
                new RecordingsListRow.RecordingRow(old, null),
            ]),
            Describe(rows));
        Assert.Equal("group:" + made.Id.ToString().ToUpperInvariant(), rows[1].Id);
    }

    [Fact]
    public void Searched_or_filtered_list_keeps_every_match_as_its_own_row_with_the_group_name()
    {
        Recording loose = Voice(13, 20), second = Voice(12, 50), first = Voice(12, 49);
        var made = Group("Campaign", first, second);

        // The search matched one part of the group and a loose recording.
        var rows = RecordingsListRow.Rows([loose, second], [made], flat: true);

        Assert.Equal(
            Describe([new RecordingsListRow.RecordingRow(loose, null), new RecordingsListRow.RecordingRow(second, "Campaign")]),
            Describe(rows));
    }

    // MARK: Selection to button

    [Fact]
    public void Group_button_follows_the_selection()
    {
        Recording a = Voice(10, 0), b = Voice(10, 1), c = Voice(10, 2), d = Voice(10, 3), e = Voice(10, 4);
        RecordingsDayGroupInput one = Group("One", a, b), two = Group("Two", c);
        RecordingsDayGroupInput[] groups = [one, two];

        Assert.Equal(RecordingsGroupAction.Create, RecordingsGroupAction.Make([d.Id, e.Id], groups));
        Assert.Equal(new RecordingsGroupAction(RecordingsGroupActionKind.Show, one.Id), RecordingsGroupAction.Make([a.Id, b.Id], groups));
        Assert.Equal(new RecordingsGroupAction(RecordingsGroupActionKind.Show, one.Id), RecordingsGroupAction.Make([a.Id], groups));
        var add = RecordingsGroupAction.Make([a.Id, d.Id, e.Id], groups);
        Assert.Equal(RecordingsGroupActionKind.Add, add.Kind);
        Assert.Equal(one.Id, add.GroupId);
        Assert.Equal([d.Id, e.Id], add.Adding!);
        Assert.Equal(RecordingsGroupAction.DifferentGroups, RecordingsGroupAction.Make([a.Id, c.Id], groups));
        Assert.Equal(RecordingsGroupAction.DifferentGroups, RecordingsGroupAction.Make([a.Id, c.Id, d.Id], groups));
    }

    // MARK: Default name

    [Fact]
    public void Default_name_is_type_date_and_start_time_of_the_first_part()
    {
        Recording later = Voice(13, 4), first = Voice(12, 49);

        var name = RecordingsGroupName.DefaultName([later, first], CultureInfo.GetCultureInfo("uk-UA"), Kyiv, _ => "Диктування");

        Assert.Equal("Диктування, 3 груд., 12:49", name);
    }

    /// <summary>Windows: English is "Voice, Dec 3, 12:49 PM" (the Mac en-US format).</summary>
    [Fact]
    public void Default_name_in_english_uses_the_english_type_and_formats()
    {
        var name = RecordingsGroupName.DefaultName([Voice(12, 49)], CultureInfo.GetCultureInfo("en-US"), Kyiv);

        Assert.Equal("Voice, Dec 3, 12:49 PM", name);
    }

    [Fact]
    public void Default_name_keeps_the_calendar_meeting_title()
    {
        var linked = Voice(13, 4) with
        {
            CalendarMeeting = new CalendarMeeting { Id = "e", CalendarId = "work", Title = "Standup", Start = At(13, 0), End = At(13, 30) },
        };

        Assert.Equal("Standup", RecordingsGroupName.DefaultName([Voice(12, 49), linked]));
    }

    // MARK: Storage

    [Fact]
    public void Adding_to_a_group_and_renaming_it_change_only_that_group()
    {
        var directory = Path.Combine(Path.GetTempPath(), "RecordingsGroupsTests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            Guid a = Guid.NewGuid(), b = Guid.NewGuid(), c = Guid.NewGuid(), d = Guid.NewGuid();
            var store = new TranscriptionBatchStorage(new AppPaths(directory));
            var batch = store.Create("Files", string.Empty, [a, c]);
            var other = store.CreateRecordingGroup("Other", [d]);
            var made = store.CreateRecordingGroup("Voice", [a, b]);

            store.AddToRecordingGroup([c, b, d], made.Id);
            store.Update(made.Id, "  Campaign  ", string.Empty);
            Assert.Throws<BatchStorageException>(() => store.AddToRecordingGroup([c], batch.Id)); // a batch is not a group

            var reloaded = new TranscriptionBatchStorage(new AppPaths(directory));
            var saved = reloaded.Batches.Single(x => x.Id == made.Id);
            Assert.Equal("Campaign", saved.Name);
            Assert.True(saved.IsRecordingGroup);
            Assert.Equal([a, b, c], saved.RecordingIds); // Parts are kept, the new one is last, a part of another group stays there.
            Assert.Equal([d], reloaded.Batches.Single(x => x.Id == other.Id).RecordingIds);
            Assert.Equal([a, c], reloaded.Batches.Single(x => x.Id == batch.Id).RecordingIds); // A batch keeps its recordings.

            // Undo of "Add to group" puts the earlier parts back; nothing else changes.
            reloaded.ReplaceRecordingIds(made.RecordingIds, made.Id);
            Assert.Equal([a, b], reloaded.Batches.Single(x => x.Id == made.Id).RecordingIds);
            Assert.Equal(3, reloaded.Batches.Count);

            var groups = RecordingsGroupAction.Groups(reloaded.Batches);
            Assert.Equal(new HashSet<Guid> { made.Id, other.Id }, groups.Select(g => g.Id).ToHashSet());
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }
}
