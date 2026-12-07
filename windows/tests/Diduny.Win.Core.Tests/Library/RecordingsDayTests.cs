using Diduny.Win.Core.Calendar;
using Diduny.Win.Core.Library;
using Diduny.Win.Core.Library.Day;
using Diduny.Win.Core.Library.Search;

namespace Diduny.Win.Core.Tests.Library;

// Port of: RecordingsDayTests (DidunyTests/RecordingsDayTests.swift). Windows drops: the inspector tests
// (RecordingVersions is stream D; RecordingsInspectorSelection is not ported) and the SwiftUI page-width layout test.
public sealed class RecordingsDayTests
{
    private static readonly TimeZoneInfo Kyiv = TimeZoneInfo.FindSystemTimeZoneById("Europe/Kyiv");

    private static readonly DateTimeOffset Day = DayTime.AtLocal(new DateTime(2026, 11, 9), Kyiv);

    private static DateTimeOffset At(int hour, int minute, int dayOffset = 0) => Day.AddMinutes((((dayOffset * 24) + hour) * 60) + minute);

    internal static Recording Recording(
        RecordingType type, int hour, int minute, double minutes = 1, int dayOffset = 0, string? text = null, CalendarMeeting? meeting = null) =>
        Make(type, At(hour, minute, dayOffset), minutes, text, meeting);

    internal static Recording Make(RecordingType type, DateTimeOffset createdAt, double minutes = 1, string? text = null, CalendarMeeting? meeting = null) => new()
    {
        Id = Guid.NewGuid(),
        CreatedAt = createdAt,
        Type = type,
        AudioFileName = "a.wav",
        DurationSeconds = minutes * 60,
        FileSizeBytes = 1,
        Status = text is null ? ProcessingStatus.Unprocessed : ProcessingStatus.Transcribed,
        TranscriptionText = text,
        CalendarMeeting = meeting is null ? null : RecordingCalendar.ToJson(meeting),
    };

    private static CalendarMeeting Event(string id, int hour, int minute, int minutes, string title = "Standup", int dayOffset = 0)
    {
        var start = At(hour, minute, dayOffset);
        return new CalendarMeeting { Id = id, CalendarId = "work", Title = title, Start = start, End = start.AddMinutes(minutes) };
    }

    private static RecordingsDay Build(
        IReadOnlyList<Recording> recordings, IReadOnlyList<CalendarMeeting>? events = null, IReadOnlyList<RecordingsDayGroupInput>? groups = null,
        NotesZoom zoom = NotesZoom.HalfHour) =>
        RecordingsDay.Build(Day, recordings, events ?? [], groups ?? [], zoom, Kyiv);

    private static string Key(CalendarMeeting meeting) => RecordingCalendar.ReminderKey(meeting);

    // MARK: Events and recordings

    [Fact]
    public void LinkedRecordingSitsInsideItsEventAndUnlinkedSitsBeside()
    {
        var standup = Event("e1", 10, 0, 30);
        var linked = Recording(RecordingType.Meeting, 10, 2, minutes: 40, meeting: standup); // runs past the end: fine
        var loose = Recording(RecordingType.Meeting, 10, 5, minutes: 10);
        var result = Build([linked, loose], [standup]);

        var slot = Assert.IsType<DayItem.EventItem>(result.Items.First(i => i.IsEvent)).Event;
        Assert.Equal([linked.Id], slot.Attached.Select(r => r.Id));
        Assert.Contains(new DayItem.RecordingItem(loose, 605, 615), result.Items);
        Assert.Equal(["e1"], RecordingsDay.OverlappingEvents(loose, result.Items).Select(m => m.Id));
        Assert.Empty(RecordingsDay.OverlappingEvents(linked, result.Items));
    }

    [Fact]
    public void EventWithoutRecordingAndRecordingWithoutEventBothShow()
    {
        var office = Event("e2", 16, 30, 60, "Office hours");
        var alone = Recording(RecordingType.Meeting, 9, 0, minutes: 20);
        var result = Build([alone], [office]);
        Assert.Equal(2, result.Items.Count);
        Assert.Contains(result.Items, i => i is DayItem.EventItem e && e.Event.Attached.Count == 0);
    }

    [Fact]
    public void LinkedEventShowsWithoutCalendarAccess()
    {
        var stored = Event("e1", 14, 0, 30, "Hiring sync");
        var linked = Recording(RecordingType.Meeting, 14, 1, minutes: 20, meeting: stored);
        var slot = Assert.IsType<DayItem.EventItem>(Build([linked]).Items[0]).Event;
        Assert.Equal("Hiring sync", slot.Meeting.Title);
        Assert.Equal([linked.Id], slot.Attached.Select(r => r.Id));
    }

    [Fact]
    public void RepeatingEventDaysDoNotMerge()
    {
        var monday = Event("weekly", 10, 0, 30);
        var other = Event("weekly", 10, 0, 30, dayOffset: 1);
        Assert.NotEqual(Key(monday), Key(other));
        var linkedToday = Recording(RecordingType.Meeting, 10, 1, meeting: monday);
        Assert.Single(Build([linkedToday], [monday, other]).Items, i => i.IsEvent); // tomorrow's occurrence is not on this day
    }

    [Fact]
    public void RecordingBelongsByStartWhenTheStoredCopyIsAnotherOccurrence()
    {
        var today = Event("weekly", 10, 0, 30);
        var stale = Event("weekly", 10, 0, 30, dayOffset: -7);
        var inside = Recording(RecordingType.Meeting, 10, 10, meeting: stale);
        var before = Recording(RecordingType.Meeting, 9, 50, meeting: stale);
        Assert.Equal(Key(today), RecordingsDay.EventKey(inside, [today]));
        Assert.Null(RecordingsDay.EventKey(before, [today])); // START must fall inside the event
    }

    [Fact]
    public void CancelledAndAllDayEventsAreHidden()
    {
        var cancelled = Event("c", 11, 0, 30) with { Cancelled = true };
        var allDay = Event("a", 0, 0, 24 * 60) with { AllDay = true };
        Assert.Empty(Build([], [cancelled, allDay]).Items);
    }

    [Fact]
    public void FilesAreListedApartFromTheScale()
    {
        var file = Recording(RecordingType.FileTranscription, 17, 10);
        var result = Build([file]);
        Assert.Empty(result.Items);
        Assert.Equal([file.Id], result.Files.Select(r => r.Id));
    }

    [Fact]
    public void OtherDaysAreLeftOut() => Assert.True(Build([Recording(RecordingType.Meeting, 10, 0, dayOffset: 1)]).IsEmpty);

    // MARK: Notes

    [Fact]
    public void NotesGroupByClockHalfHourAndAGroupOfOneShowsTheNote()
    {
        Recording a = Recording(RecordingType.Voice, 10, 2), b = Recording(RecordingType.Voice, 10, 29), c = Recording(RecordingType.Voice, 10, 31);
        var result = Build([a, b, c]);
        Assert.Equal(2, result.Items.Count);
        var group = Assert.IsType<DayItem.NotesItem>(result.Items[0]).Group;
        Assert.Equal([a.Id, b.Id], group.Recordings.Select(r => r.Id));
        Assert.Equal(600, group.BucketStartMinute);
        Assert.Equal(new DayItem.RecordingItem(c, 631, 632), result.Items[1]);
    }

    [Fact]
    public void ZoomingInMakesGroupsFinerDownToSingleNotes()
    {
        Recording[] notes = [Recording(RecordingType.Voice, 10, 2), Recording(RecordingType.Voice, 10, 12), Recording(RecordingType.Voice, 10, 14)];
        Assert.Single(Build(notes, zoom: NotesZoom.HalfHour).Items);
        Assert.Equal(2, Build(notes, zoom: NotesZoom.TenMinutes).Items.Count);
        Assert.Equal(3, Build(notes, zoom: NotesZoom.Single).Items.Count);
        Assert.Null(NotesZoom.HalfHour.ZoomedOut());
        Assert.Null(NotesZoom.Single.ZoomedIn());
        Assert.Equal(NotesZoom.QuarterHour, NotesZoom.HalfHour.ZoomedIn());
        var heights = Enum.GetValues<NotesZoom>().Select(z => z.HourHeight()).ToList();
        Assert.Equal(heights.Order(), heights);
    }

    [Fact]
    public void FortyNotesInHalfAnHourStayOneRowWithACountAndAFilter()
    {
        var notes = Enumerable.Range(0, 40)
            .Select(i => Recording(RecordingType.Voice, 18, 30 + (i % 30), text: i < 30 ? $"note {i}" : null))
            .ToList();
        notes.Add(Recording(RecordingType.Voice, 18, 59, minutes: 2.0 / 60));
        var result = Build(notes);
        var group = Assert.IsType<DayItem.NotesItem>(Assert.Single(result.Items)).Group;
        Assert.Equal(41, group.Recordings.Count);
        var (shown, hidden) = NotesGroupRows.Visible(group.Recordings);
        Assert.Equal(8, shown.Count);
        Assert.Equal(33, hidden);
        Assert.True(NotesListFilters.ShowsFilter(group.Recordings));
        Assert.Equal(11, NotesListFilter.WithoutTranscript.Apply(group.Recordings).Count);
        Assert.Equal(41, NotesListFilter.All.Apply(group.Recordings).Count);
    }

    [Fact]
    public void NoteDuringAMeetingStaysBesideTheEventUntilAttached()
    {
        var meeting = Event("e1", 14, 0, 60);
        var note = Recording(RecordingType.Voice, 14, 20);
        var result = Build([note], [meeting]);
        Assert.Contains(new DayItem.RecordingItem(note, 860, 861), result.Items);
        Assert.Single(RecordingsDay.OverlappingEvents(note, result.Items));
        var attached = Recording(RecordingType.Voice, 14, 20, meeting: meeting);
        var slot = Assert.IsType<DayItem.EventItem>(Build([attached], [meeting]).Items[0]).Event;
        Assert.Single(slot.Attached);
    }

    // MARK: Groups

    [Fact]
    public void GroupShowsAsOneBlockAndALoneMemberFallsBack()
    {
        Recording a = Recording(RecordingType.Meeting, 9, 0, minutes: 30), b = Recording(RecordingType.Meeting, 9, 40, minutes: 20);
        var group = new RecordingsDayGroupInput(Guid.NewGuid(), "Campaign", [b.Id, a.Id]);
        var shown = Assert.IsType<DayItem.GroupItem>(Assert.Single(Build([a, b], groups: [group]).Items));
        Assert.Equal([a.Id, b.Id], shown.Group.Recordings.Select(r => r.Id));
        Assert.Equal(540, shown.StartMinute);
        Assert.Equal(600, shown.EndMinute);

        var lonely = new RecordingsDayGroupInput(Guid.NewGuid(), "One", [a.Id]);
        Assert.Equal([new DayItem.RecordingItem(a, 540, 570)], Build([a], groups: [lonely]).Items);
    }

    // MARK: Placement

    [Fact]
    public void BlocksStartAtTheirTimeAndAreAsTallAsTheyLast()
    {
        var longOne = Recording(RecordingType.Meeting, 10, 15, minutes: 45);
        var shortOne = Recording(RecordingType.Meeting, 12, 0, minutes: 0.5);
        var placement = RecordingsDayPlacement.Place(Build([longOne, shortOne]).Items, 96);
        var longFrame = placement.Frames.First(f => f.Id == "recording:" + longOne.Id.ToString().ToUpperInvariant());
        Assert.Equal(10, placement.StartHour);
        Assert.Equal(24, longFrame.Top); // 10:15 is a quarter of an hour below 10:00
        Assert.Equal(72, longFrame.Height);
        Assert.Equal(72, longFrame.TrueHeight);
        var shortFrame = placement.Frames.First(f => f.Id == "recording:" + shortOne.Id.ToString().ToUpperInvariant());
        Assert.Equal(RecordingsDayPlacement.MinimumHeight, shortFrame.Height);
        Assert.True(Math.Abs(shortFrame.TrueHeight - 0.8) < 0.001);
        Assert.Equal(192, placement.Hours.First(h => h.Hour == 12).Y);
    }

    [Fact]
    public void TodayKeepsTheScaleOpenThroughTheCurrentTime()
    {
        var morning = RecordingsDayPlacement.Place(Build([Recording(RecordingType.Meeting, 11, 0, minutes: 30)]).Items, 96, nowMinute: (18 * 60) + 30);
        Assert.Equal(11, morning.StartHour);
        Assert.Equal(19, morning.Hours[^1].Hour);
        var before = RecordingsDayPlacement.Place(Build([Recording(RecordingType.Meeting, 15, 0, minutes: 20)]).Items, 96, nowMinute: (8 * 60) + 10);
        Assert.Equal(8, before.StartHour);
        var empty = RecordingsDayPlacement.Place([], 96, nowMinute: (18 * 60) + 5);
        Assert.Equal(18, empty.StartHour);
        Assert.Equal([18, 19], empty.Hours.Select(h => h.Hour));
        Assert.True(empty.Height > 0);
    }

    [Fact]
    public void OverlappingBlocksGoIntoLanes()
    {
        CalendarMeeting review = Event("r", 16, 30, 60), office = Event("o", 16, 30, 60, "Office");
        var later = Recording(RecordingType.Meeting, 18, 0, minutes: 30);
        var placement = RecordingsDayPlacement.Place(Build([later], [review, office]).Items, 96);
        var events = placement.Frames.Where(f => f.Id.StartsWith("event:", StringComparison.Ordinal)).ToList();
        Assert.Equal([2, 2], events.Select(f => f.Columns));
        Assert.Equal([0, 1], events.Select(f => f.Column).Order());
        Assert.Equal(1, placement.Frames.First(f => f.Id.StartsWith("recording:", StringComparison.Ordinal)).Columns);
    }

    [Fact]
    public void LanesReuseAFreeLaneAndShareTheClusterCount()
    {
        var lanes = RecordingsDayPlacement.Lanes([("a", 0, 100), ("b", 10, 30), ("c", 40, 60), ("d", 200, 220)]);
        Assert.Equal((0, 2), lanes["a"]);
        Assert.Equal((1, 2), lanes["b"]);
        Assert.Equal((1, 2), lanes["c"]); // c reuses the lane b freed
        Assert.Equal((0, 1), lanes["d"]);
    }

    [Fact]
    public void RecordingsInsideAnEventSitAtTheirRealTimes()
    {
        var interview = Event("i", 12, 0, 60);
        var first = Recording(RecordingType.Meeting, 12, 1, minutes: 59, meeting: interview);
        var second = Recording(RecordingType.Meeting, 13, 2, minutes: 45, meeting: interview); // runs past the end
        var items = Build([first, second], [interview]).Items;
        var slot = Assert.IsType<DayItem.EventItem>(items[0]);
        var inner = RecordingsDayPlacement.Children(slot.Event.Spans, slot.StartMinute, 96);
        Assert.True(Math.Abs(inner[0].Top - 1.6) < 0.001 && Math.Abs(inner[1].Top - 99.2) < 0.001);
        Assert.True(Math.Abs(inner[1].Height - 72) < 0.001);
        var frame = RecordingsDayPlacement.Place(items, 96).Frames[0];
        Assert.True(Math.Abs(frame.Height - (99.2 + 72)) < 0.001); // the event column holds a recording that runs past its end
        Assert.Equal(96, frame.TrueHeight); // the event itself spans its time
    }

    [Fact]
    public void ProcessingStateShowsOnTheBlockAndItsParent()
    {
        var working = Recording(RecordingType.Meeting, 10, 0) with { Status = ProcessingStatus.Processing };
        var failed = Recording(RecordingType.Voice, 10, 0) with { Status = ProcessingStatus.Failed };
        var done = Recording(RecordingType.Voice, 10, 0, text: "ok");
        Assert.Equal(RecordingsProcessingState.Working, RecordingsProcessing.Of(working));
        Assert.Equal(RecordingsProcessingState.Failed, RecordingsProcessing.Of(failed));
        Assert.Equal(RecordingsProcessingState.None, RecordingsProcessing.Of(done));
        Assert.Equal(RecordingsProcessingState.Working, RecordingsProcessing.Of([done, failed, working]));
        Assert.Equal(RecordingsProcessingState.Failed, RecordingsProcessing.Of([done, failed]));
        Assert.Equal(RecordingsProcessingState.None, RecordingsProcessing.Of([done]));
    }

    // MARK: Week, segments, names

    [Fact]
    public void WeekHasSevenDaysContainingTheDay()
    {
        var week = RecordingsWeek.Days(Day.AddHours(13), DayOfWeek.Monday, Kyiv);
        Assert.Equal(7, week.Count);
        Assert.Contains(Day, week);
        Assert.Equal(DayOfWeek.Monday, TimeZoneInfo.ConvertTime(week[0], Kyiv).DayOfWeek); // OPEN-QUESTION Q69: uk starts on Monday
        Assert.Equal(DayOfWeek.Sunday, TimeZoneInfo.ConvertTime(RecordingsWeek.Days(Day, DayOfWeek.Sunday, Kyiv)[0], Kyiv).DayOfWeek);
    }

    [Fact]
    public void SegmentsReplaceTheTypeDropdown()
    {
        Recording meeting = Recording(RecordingType.Meeting, 9, 0), note = Recording(RecordingType.Translation, 9, 0), file = Recording(RecordingType.FileTranscription, 9, 0);
        Assert.True(RecordingsSegment.Meetings.Matches(meeting) && !RecordingsSegment.Meetings.Matches(note));
        Assert.True(RecordingsSegment.Notes.Matches(note) && !RecordingsSegment.Notes.Matches(file));
        Assert.True(RecordingsSegment.FilesAndLinks.Matches(file) && !RecordingsSegment.FilesAndLinks.Matches(meeting));
        Assert.All([meeting, note, file], r => Assert.True(RecordingsSegment.All.Matches(r)));
    }

    [Fact]
    public void NameSuggestionComesFromTheEventElseTheTranscript()
    {
        var linked = Recording(RecordingType.Meeting, 10, 0, meeting: Event("e", 10, 0, 30, "Hiring sync"));
        Assert.Null(RecordingNameSuggestion.Make(linked, "Meeting")); // the title already is the event's
        linked = linked with { Title = "Candidates, round 2" };
        Assert.Equal(new RecordingNameSuggestion(RecordingNameSuggestion.SuggestionSource.Event, "Hiring sync"), RecordingNameSuggestion.Make(linked, "Meeting"));

        var spoken = Recording(RecordingType.Meeting, 10, 0, text: "Plan for December and the contract. Then other things.");
        Assert.Equal(
            new RecordingNameSuggestion(RecordingNameSuggestion.SuggestionSource.Transcript, "Plan for December and the contract"),
            RecordingNameSuggestion.Make(spoken, "Meeting"));

        Assert.Null(RecordingNameSuggestion.Make(Recording(RecordingType.Meeting, 10, 0), "Meeting"));
    }

    [Fact]
    public void VoiceNotesCanAttachButFilesCannot()
    {
        Assert.True(RecordingsDay.CanAttachCalendarEvent(RecordingType.Voice));
        Assert.True(RecordingsDay.CanAttachCalendarEvent(RecordingType.Meeting));
        Assert.False(RecordingsDay.CanAttachCalendarEvent(RecordingType.FileTranscription));
    }

    // MARK: Cache, DST, drag, scroll

    [Fact]
    public void TheDayIsBuiltOncePerInputChangeNotPerRead()
    {
        var many = Enumerable.Range(0, 500)
            .Select(i => Recording(i % 3 == 0 ? RecordingType.Voice : RecordingType.Meeting, 8 + (i % 12), i % 60))
            .ToList();
        var cache = new RecordingsDayCache();
        RecordingsDayCache.Inputs Inputs(NotesZoom zoom) => new(At(13, 0), many, [], [], zoom);
        cache.Update(Inputs(NotesZoom.HalfHour), Kyiv);
        cache.Update(Inputs(NotesZoom.HalfHour), Kyiv);
        Assert.Equal(1, cache.Builds); // same inputs, no rebuild
        _ = cache.Day;
        _ = cache.Day;
        cache.Update(Inputs(NotesZoom.QuarterHour), Kyiv);
        Assert.Equal(2, cache.Builds); // one zoom step, one rebuild
    }

    [Fact]
    public void DstDayAndEventsCrossingMidnightStayOnTheirDay()
    {
        // 2026-03-29 is 23 hours long in Kyiv (clocks go forward at 03:00).
        var dst = DayTime.AtLocal(new DateTime(2026, 3, 29, 22, 0, 0), Kyiv);
        var late = Make(RecordingType.Meeting, dst);
        var built = RecordingsDay.Build(dst, [late], [], [], NotesZoom.HalfHour, Kyiv);
        Assert.Single(built.Items);
        Assert.Equal(22 * 60, built.Items[0].StartMinute); // wall clock, so the 22:00 label is right on a DST day

        var overnight = Event("n", 23, 30, 60);
        var today = Build([], [overnight]).Items;
        Assert.True(Math.Abs(today[0].EndMinute - (24 * 60)) < 0.001); // clipped at midnight
        var tomorrow = RecordingsDay.Build(At(12, 0, dayOffset: 1), [], [overnight], [], NotesZoom.HalfHour, Kyiv).Items;
        Assert.True(Math.Abs(tomorrow[0].StartMinute) < 0.001); // shows from 0:00 on the next day
    }

    [Fact]
    public void AutumnDstDayKeepsWallClockTimes()
    {
        // Spec 12 section 7.4: the last Sunday of October, Europe/Kyiv: blocks after 03:00 at their wall-clock times.
        var nine = DayTime.AtLocal(new DateTime(2026, 10, 25, 9, 0, 0), Kyiv);
        var built = RecordingsDay.Build(nine, [Make(RecordingType.Meeting, nine)], [], [], NotesZoom.HalfHour, Kyiv);
        Assert.Equal(9 * 60, built.Items[0].StartMinute);
    }

    [Fact]
    public void DraggingOutOfItsOwnEventDetachesAndNothingElseDoes()
    {
        Assert.Equal(RecordingsDrop.Detach, RecordingsDrop.Decide("a", null));
        Assert.Equal(new RecordingsDrop.Attach("b"), RecordingsDrop.Decide("a", "b"));
        Assert.Equal(RecordingsDrop.Nothing, RecordingsDrop.Decide("a", "a"));
        Assert.Equal(RecordingsDrop.Nothing, RecordingsDrop.Decide(null, null));
        Assert.Equal(new RecordingsDrop.Attach("b"), RecordingsDrop.Decide(null, "b"));

        var meeting = Event("e", 12, 0, 90);
        var inside = Recording(RecordingType.Meeting, 13, 0, meeting: meeting);
        var loose = Recording(RecordingType.Meeting, 9, 0);
        var items = Build([inside, loose], [meeting]).Items;
        Assert.Equal(Key(meeting), RecordingsDrop.SourceEventKey(inside.Id, items));
        Assert.Null(RecordingsDrop.SourceEventKey(loose.Id, items));
    }

    [Fact]
    public void ScrollGoesToNowOrTheFirstItem()
    {
        var items = Build([Recording(RecordingType.Meeting, 11, 30), Recording(RecordingType.Meeting, 9, 15)]).Items;
        Assert.Equal(555, RecordingsDayScroll.TargetMinute(items, null));
        Assert.Equal(840, RecordingsDayScroll.TargetMinute(items, 840));
        Assert.Null(RecordingsDayScroll.TargetMinute([], null));
        Assert.Equal(845, RecordingsDayScroll.MinuteOfDay(At(14, 5), Kyiv));
    }

    [Fact]
    public void DictationTranslationsGroupWithVoiceNotesAndMeetingTranslationsStayMeetings()
    {
        Recording voice = Recording(RecordingType.Voice, 13, 2), translation = Recording(RecordingType.Translation, 13, 10);
        var meetingTranslation = Recording(RecordingType.MeetingTranslation, 13, 5, minutes: 20);
        var items = Build([voice, translation, meetingTranslation]).Items;
        Assert.Equal(2, items.Count); // one notes group plus the meeting
        var group = items.OfType<DayItem.NotesItem>().Single().Group;
        Assert.Equal([voice.Id, translation.Id], group.Recordings.Select(r => r.Id));
        Assert.True(RecordingsSegment.Notes.Matches(translation) && !RecordingsSegment.Notes.Matches(meetingTranslation));
        Assert.True(RecordingsSegment.Meetings.Matches(meetingTranslation));
    }

    [Fact]
    public void LanesNeverGetNarrowerThanReadableAndTheRestBecomePlusN()
    {
        Assert.Equal(2, RecordingsDayPlacement.MaxLanes(290, 120));
        Assert.Equal(1, RecordingsDayPlacement.MaxLanes(100, 120));
        Assert.Equal(8, RecordingsDayPlacement.MaxLanes(1000, 120));
        Assert.Equal(int.MaxValue, RecordingsDayPlacement.MaxLanes(double.PositiveInfinity, 120));
        var four = Enumerable.Range(0, 4).Select(i => new DayFrame(i.ToString(System.Globalization.CultureInfo.InvariantCulture), i, 50, 50, i, 4)).ToList();
        var later = new DayFrame("later", 300, 30, 30, 0, 1);
        var (frames, overflow) = RecordingsDayPlacement.Fit([.. four, later], 2);
        Assert.Equal(["0", "1", "later"], frames.Select(f => f.Id));
        Assert.Equal([2, 2, 1], frames.Select(f => f.Columns));
        Assert.Equal([new DayOverflow(2, ["2", "3"])], overflow);

        // Width test (from the Mac page-width snapshot): a 266 epx rail holds two lanes at most.
        var events = Enumerable.Range(0, 4).Select(i => Event($"e{i}", 16, 0, 60, $"E{i}")).ToList();
        var placement = RecordingsDayPlacement.Place(Build([], events).Items, 96, width: 266);
        Assert.Equal(2, placement.Frames.Count);
        Assert.Equal(2, placement.Overflow[0].Ids.Count);
    }

    [Fact]
    public void AStackedEventKeepsItsTitleAboveItsRecordings()
    {
        var meeting = Event("e", 12, 0, 90);
        var first = Recording(RecordingType.Meeting, 12, 1, minutes: 50, meeting: meeting);
        var slot = Assert.IsType<DayItem.EventItem>(Build([first], [meeting]).Items[0]);
        var inner = RecordingsDayPlacement.Children(slot.Event.Spans, slot.StartMinute, 96, topInset: 34)[0];
        Assert.Equal(34, inner.Top);
        Assert.True(Math.Abs(inner.Top + inner.Height - (51.0 / 60 * 96)) < 0.001); // still ends at its true time
    }

    [Fact]
    public void ReminderKeyPrintsTheEpochAsSwiftDoes()
    {
        var meeting = new CalendarMeeting { Id = "x", CalendarId = "c", Title = "t", Start = DateTimeOffset.FromUnixTimeSeconds(1_762_675_200), End = DateTimeOffset.FromUnixTimeSeconds(1_762_677_000) };
        Assert.Equal("x|1762675200.0", RecordingCalendar.ReminderKey(meeting));
        Assert.Equal("x|1762675200.5", RecordingCalendar.ReminderKey(meeting with { Start = meeting.Start.AddMilliseconds(500) }));
    }
}
