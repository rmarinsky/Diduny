using System.Globalization;
using Diduny.Win.Core.Calendar;
using Diduny.Win.Services;

namespace Diduny.Win.Calendar;

/// <summary>
/// Formats the Core calendar texts with the resource strings (spec 12 sections 4, 5). Times use the UI language's short
/// time ("16:30", "4:30 PM"), weekdays the wide name, dates "31 Oct" / «31 жовт.».
/// </summary>
internal sealed class CalendarTextFormatter(Localizer strings)
{
    private CultureInfo Culture { get; } = CultureInfo.GetCultureInfo(strings.Language);

    public Localizer Strings => strings;

    /// <summary>Port of: CalendarMeeting.statusLine ("Starts in 12 min", "Started 6 min ago · ends 16:30").</summary>
    public string StatusLine(CalendarMeeting meeting, DateTimeOffset now) => meeting.StatusLine(now, TimeZoneInfo.Local, Culture, Text);

    public string Time(DateTimeOffset time) => time.ToLocalTime().ToString("t", Culture);

    /// <summary>Port of: CalendarMeeting.scheduleLine: "Microsoft Teams · 16:00 – 16:30 (30 min)".</summary>
    public string Schedule(CalendarMeeting meeting) => meeting.ScheduleLine(TimeZoneInfo.Local, Culture, Text);

    /// <summary>Port of: CalendarMeeting.attendeeSummary joined with " · ".</summary>
    public string AttendeeSummary(IReadOnlyList<CalendarAttendee> attendees) => CalendarMeetingRules.AttendeeSummary(attendees, Culture, Text);

    /// <summary>"Diduny · title · 12m" countdown part: "Now" once it started.</summary>
    public string Countdown(CalendarMeeting meeting, DateTimeOffset now) => meeting.ShortCountdown(now, Text);

    /// <summary>"Today (Mon, 7 Dec)" day header (spec 12 section 5.2).</summary>
    public string DayHeader(DateTimeOffset day, bool isToday) =>
        string.Format(Culture, strings[isToday ? "TrayCal_Today" : "TrayCal_Tomorrow"], day.ToString("ddd, d MMM", Culture));

    /// <summary>The attendee name, or "Unknown attendee".</summary>
    public string Name(CalendarAttendee attendee) => attendee.DisplayName(Text);

    private string Text(string key) => strings[key];
}
