using Diduny.Win.Core.Calendar;
using Diduny.Win.Core.Calendar.Reminders;
using static Diduny.Win.Core.Tests.Calendar.Reminders.ReminderMeetings;

namespace Diduny.Win.Core.Tests.Calendar.Reminders;

// Port of: StatusMenuBuilder.calendarItems and row (Diduny/Features/MenuBar/MenuBarContentView.swift), and
// CalendarMenuLabel (Diduny/Features/Calendar/CalendarSettingsSection.swift). The Mac has no unit test for them
// (the menu is covered by screenshot tests); these follow spec 12 section 5.
public sealed class TrayCalendarBlockTests
{
    private const string Meet = "https://meet.google.com/abc-defg-hij";

    private static DateTimeOffset At(int day, int hour, int minute) => Kyiv2026(10, day, hour, minute);

    [Fact]
    public void Block_is_timeline_next_meeting_then_today_and_tomorrow_rows()
    {
        var now = At(23, 12, 53);
        var ended = Make("tennis", At(23, 9, 0), At(23, 10, 0));
        var current = Make("current", At(23, 12, 30), At(23, 13, 0), Meet) with { MyResponse = CalendarResponse.Tentative };
        var tomorrow = Make("standup", At(24, 10, 0), At(24, 10, 15), Meet);

        var block = TrayCalendarBlock.Build(true, [tomorrow, current, ended], new CalendarReminderPreferences(), now, Kyiv);

        Assert.IsType<TrayCalendarEntry.Timeline>(block[0]);
        var next = Assert.IsType<TrayCalendarEntry.NextMeeting>(block[1]);
        Assert.Equal("current", next.Meeting.Id);
        Assert.True(next.Joinable);
        Assert.Equal(new TrayCalendarEntry.DayHeader(At(23, 0, 0), true), block[2]);
        var rows = block.OfType<TrayCalendarEntry.Row>().ToList();
        Assert.Equal(["tennis", "current", "standup"], rows.Select(r => r.Meeting.Id));
        Assert.Equal([CalendarPhase.Past, CalendarPhase.Current, CalendarPhase.Upcoming], rows.Select(r => r.Phase));
        Assert.True(rows[1].Tentative);
        Assert.False(rows[0].Tentative);
        Assert.Equal(new TrayCalendarEntry.DayHeader(At(24, 0, 0), false), block[5]);
    }

    [Fact]
    public void Tomorrow_off_meetings_without_a_link_off_and_hidden_names()
    {
        var now = At(23, 12, 0);
        var inPerson = Make("lunch", At(23, 13, 0), At(23, 14, 0), title: "Lunch with Olena");
        var tomorrow = Make("standup", At(24, 10, 0), At(24, 10, 15), Meet);
        var preferences = new CalendarReminderPreferences { ShowTomorrow = false, ShowWithoutLink = false, HideNames = true };

        var block = TrayCalendarBlock.Build(true, [inPerson, tomorrow], preferences, now, Kyiv);

        Assert.DoesNotContain(block, e => e is TrayCalendarEntry.Row r && r.Meeting.Id == "lunch");
        Assert.DoesNotContain(block, e => e is TrayCalendarEntry.DayHeader { IsToday: false });
        Assert.IsType<TrayCalendarEntry.Empty>(block[^1]);
        Assert.All(block.OfType<TrayCalendarEntry.Row>(), r => Assert.Null(r.Title));
    }

    [Fact]
    public void Not_connected_has_no_block_and_connected_without_meetings_says_none()
    {
        var now = At(23, 12, 0);
        Assert.Empty(TrayCalendarBlock.Build(false, [], new CalendarReminderPreferences(), now, Kyiv));
        var block = TrayCalendarBlock.Build(true, [], new CalendarReminderPreferences(), now, Kyiv);
        Assert.Equal(2, block.Count);
        Assert.IsType<TrayCalendarEntry.Empty>(block[1]);
    }

    [Fact]
    public void Row_titles_agenda_lines_and_tooltip_titles_are_cut()
    {
        Assert.Equal(new string('a', 40), TrayCalendarBlock.RowTitle(new string('a', 40)));
        Assert.Equal(new string('a', 39) + "…", TrayCalendarBlock.RowTitle(new string('a', 41)));
        Assert.Equal(["one", "two", new string('x', 59) + "…", "four"], TrayCalendarBlock.AgendaLines("one\n\ntwo\r\n" + new string('x', 61) + "\nfour\nfive"));
        Assert.Empty(TrayCalendarBlock.AgendaLines(null));
        Assert.Equal(new string('t', 32), TrayCalendarBlock.TooltipTitle(new string('t', 40)));
    }

    [Fact]
    public void Tooltip_names_the_first_meeting_within_the_display_minutes()
    {
        var now = Epoch1800;
        var soon = Make("soon", now.AddMinutes(5), now.AddMinutes(35));

        Assert.Equal(soon, TrayCalendarBlock.TooltipMeeting([soon], 15, now));
        Assert.Null(TrayCalendarBlock.TooltipMeeting([soon], 0, now));
        Assert.Null(TrayCalendarBlock.TooltipMeeting([], 60, now));
        Assert.Equal("5m", soon.ShortCountdown(now, k => k));
    }
}
