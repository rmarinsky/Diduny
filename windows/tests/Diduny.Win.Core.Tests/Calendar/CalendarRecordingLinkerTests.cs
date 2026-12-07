using Diduny.Win.Core.Calendar;
using Diduny.Win.Core.Library;
using Diduny.Win.Core.Tests.Library;

namespace Diduny.Win.Core.Tests.Calendar;

// Spec 12 section 3.2 and task list section 14.2 (Stream A): the linker on a real library with the fake connection.
// The Mac has no unit test for CalendarRecordingLinker; the match rules are covered by CalendarMeetingTests.
public sealed class CalendarRecordingLinkerTests : LibraryTestBase
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly DateTimeOffset Nine = new(2026, 12, 3, 9, 0, 0, TimeSpan.Zero);

    private static Recording Meeting(DateTimeOffset start, DateTimeOffset end, RecordingType type = RecordingType.Meeting) =>
        Row(Guid.NewGuid(), ProcessingStatus.Transcribed, type: type) with { CreatedAt = start, EndedAt = end, DurationSeconds = (end - start).TotalSeconds };

    private static CalendarMeeting Event(string id, DateTimeOffset start, DateTimeOffset end) =>
        CalendarTestSupport.Meeting(id, start, end);

    /// <summary>Gives each row an audio file, so the start-up rules keep it.</summary>
    private Recording[] WithAudio(Recording[] rows) => [.. rows.Select(r =>
    {
        var name = RecordingsLibraryStorage.UuidString(r.Id) + ".flac";
        AudioFile(name);
        return r with { AudioFileName = name };
    })];

    private async Task<RecordingsLibrary> LibraryWith(params Recording[] rows)
    {
        WriteMetadata(WithAudio(rows));
        var library = new RecordingsLibrary(Paths, Options());
        await library.LoadAsync(Ct);
        return library;
    }

    [Fact]
    public async Task Links_one_row_and_stores_candidates_for_an_ambiguous_one()
    {
        var linked = Meeting(Nine.AddMinutes(1), Nine.AddMinutes(29));
        var ambiguous = Meeting(Nine.AddHours(3), Nine.AddHours(4));
        var voice = Meeting(Nine.AddMinutes(1), Nine.AddMinutes(29), RecordingType.Voice);
        using var library = await LibraryWith(linked, ambiguous, voice);
        var connection = new FakeCalendarConnection();
        connection.SetMeetings(
        [
            Event("sync", Nine, Nine.AddMinutes(30)),
            Event("a", Nine.AddHours(3), Nine.AddHours(4)),
            Event("b", Nine.AddHours(3), Nine.AddHours(4)),
        ], Now);
        var linker = new CalendarRecordingLinker(connection, () => connection.LinkerState, library);

        await linker.RunAsync(Ct);

        var rows = library.Items.ToDictionary(r => r.Id);
        Assert.Equal("sync", rows[linked.Id].CalendarMeeting!.Id);
        Assert.Null(rows[linked.Id].CalendarCandidates);
        Assert.Null(rows[ambiguous.Id].CalendarMeeting);
        Assert.Equal(["a", "b"], rows[ambiguous.Id].CalendarCandidates!.Select(m => m.Id).Order());
        Assert.Null(rows[voice.Id].CalendarMeeting);
        var read = Assert.Single(connection.Reads);
        Assert.Equal(Nine.AddMinutes(1) - TimeSpan.FromHours(1), read.From);
        Assert.Equal(Nine.AddHours(5), read.To);
        Assert.Equal(ambiguous.Id, ReadMetadata().Single(r => r.CalendarCandidates is not null).Id);
    }

    [Fact]
    public async Task Skips_when_event_details_are_off_or_nothing_is_selected()
    {
        using var library = await LibraryWith(Meeting(Nine, Nine.AddMinutes(30)));
        var connection = new FakeCalendarConnection { EventDetails = false };
        connection.SetMeetings([Event("sync", Nine, Nine.AddMinutes(30))], Now);
        var linker = new CalendarRecordingLinker(connection, () => connection.LinkerState, library);

        await linker.RunAsync(Ct);
        var none = new CalendarRecordingLinker(connection, () => new CalendarLinkerState(true, true, []), library);
        await none.RunAsync(Ct);

        Assert.Empty(connection.Reads);
        Assert.Null(library.Items.Single().CalendarMeeting);
    }

    [Fact]
    public async Task Does_not_read_again_until_the_calendar_changes()
    {
        using var library = await LibraryWith(Meeting(Nine, Nine.AddMinutes(30)));
        var connection = new FakeCalendarConnection();
        connection.SetMeetings([Event("other", Nine.AddDays(2), Nine.AddDays(2).AddHours(1))], Now);
        var linker = new CalendarRecordingLinker(connection, () => connection.LinkerState, library);

        await linker.RunAsync(Ct);
        await linker.RunAsync(Ct);
        Assert.Single(connection.Reads);

        connection.SetMeetings([Event("sync", Nine, Nine.AddMinutes(30))], Now);
        linker.CalendarChanged();
        await linker.RunAsync(Ct);

        Assert.Equal(2, connection.Reads.Count);
        Assert.Equal("sync", library.Items.Single().CalendarMeeting!.Id);
    }

    [Fact]
    public async Task A_failed_read_changes_nothing_and_retries_next_time()
    {
        using var library = await LibraryWith(Meeting(Nine, Nine.AddMinutes(30)));
        var connection = new FakeCalendarConnection { ReadFailure = new CalendarReadException(CalendarReadError.Network) };
        connection.SetMeetings([Event("sync", Nine, Nine.AddMinutes(30))], Now);
        var linker = new CalendarRecordingLinker(connection, () => connection.LinkerState, library);

        await linker.RunAsync(Ct);
        Assert.Null(library.Items.Single().CalendarMeeting);

        connection.ReadFailure = null;
        await linker.RunAsync(Ct);

        Assert.Equal("sync", library.Items.Single().CalendarMeeting!.Id);
    }

    [Fact]
    public void Pending_skips_linked_declined_waiting_and_live_rows()
    {
        var open = Meeting(Nine, Nine.AddMinutes(30));
        var rows = new[]
        {
            open,
            Meeting(Nine, Nine.AddMinutes(30)) with { CalendarMeeting = Event("x", Nine, Nine.AddMinutes(30)) },
            Meeting(Nine, Nine.AddMinutes(30)) with { CalendarLinkDeclined = true },
            Meeting(Nine, Nine.AddMinutes(30)) with { CalendarCandidates = [Event("x", Nine, Nine.AddMinutes(30))] },
            Meeting(Nine, Nine.AddMinutes(30)) with { Status = ProcessingStatus.Recording },
            Meeting(Nine, Nine.AddMinutes(30), RecordingType.Voice),
            Meeting(Nine, Nine) with { DurationSeconds = 0 },
        };

        Assert.Equal([open.Id], CalendarRecordingLinker.Pending(rows).Select(r => r.Id));
    }

    [Fact]
    public void Recordings_less_than_a_day_apart_share_one_window()
    {
        var a = (Guid.NewGuid(), Nine, Nine.AddHours(1));
        var b = (Guid.NewGuid(), Nine.AddHours(20), Nine.AddHours(21));
        var c = (Guid.NewGuid(), Nine.AddDays(3), Nine.AddDays(3).AddHours(1));

        var windows = CalendarRecordingLinker.Windows([c, a, b]);

        Assert.Equal([(Nine, Nine.AddHours(21)), (Nine.AddDays(3), Nine.AddDays(3).AddHours(1))], windows);
    }

    [Fact]
    public void Storage_keeps_a_row_the_person_declined_or_linked()
    {
        var declined = Meeting(Nine, Nine.AddMinutes(30)) with { CalendarLinkDeclined = true };
        var linked = Meeting(Nine, Nine.AddMinutes(30)) with { CalendarMeeting = Event("mine", Nine, Nine.AddMinutes(30)) };
        WriteMetadata(WithAudio([declined, linked]));
        var storage = MakeStorage();
        var other = CalendarRecordingMatch.Linked(Event("other", Nine, Nine.AddMinutes(30)));

        Assert.True(storage.ApplyCalendarMatches(new Dictionary<Guid, CalendarRecordingMatch> { [declined.Id] = other, [linked.Id] = other }));

        var rows = ReadMetadata().ToDictionary(r => r.Id);
        Assert.Null(rows[declined.Id].CalendarMeeting);
        Assert.Equal("mine", rows[linked.Id].CalendarMeeting!.Id);
    }

    [Fact]
    public void Storage_rolls_back_when_the_write_fails()
    {
        var row = Meeting(Nine, Nine.AddMinutes(30));
        WriteMetadata(WithAudio([row]));
        var storage = MakeStorage(Options(metadataWriter: (_, _) => false));

        Assert.False(storage.ApplyCalendarMatches(new Dictionary<Guid, CalendarRecordingMatch>
        {
            [row.Id] = CalendarRecordingMatch.Linked(Event("sync", Nine, Nine.AddMinutes(30))),
        }));

        Assert.Null(storage.Recordings.Single().CalendarMeeting);
    }
}
