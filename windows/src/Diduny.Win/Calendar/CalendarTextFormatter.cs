using System.Globalization;
using Diduny.Win.Core.Calendar;
using Diduny.Win.Core.Calendar.Reminders;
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

    public string Format(CalendarText text)
    {
        ArgumentNullException.ThrowIfNull(text);
        return text.Args.Length == 0
            ? strings[text.Key]
            : string.Format(Culture, strings[text.Key], [.. text.Args.Select(Argument)]);
    }

    public string Time(DateTimeOffset time) => time.ToLocalTime().ToString("t", Culture);

    /// <summary>Port of: CalendarMeeting.scheduleLine: "Microsoft Teams · 16:00 – 16:30 (30 min)".</summary>
    public string Schedule(CalendarMeeting meeting)
    {
        var (service, start, end, minutes) = meeting.ScheduleParts();
        var line = $"{Time(start)} – {Time(end)} {string.Format(Culture, strings["Reminder_LengthMinutes"], minutes)}";
        return service is null ? line : $"{service} · {line}";
    }

    /// <summary>Port of: CalendarMeeting.attendeeSummary joined with " · ".</summary>
    public string AttendeeSummary(IReadOnlyList<CalendarAttendee> attendees) =>
        string.Join(" · ", ReminderMeetingRules.AttendeeSummary(attendees).Select(Format));

    /// <summary>"Diduny · title · 12m" countdown part: "Now" once it started.</summary>
    public string Countdown(CalendarMeeting meeting, DateTimeOffset now) => meeting.ShortCountdown(now) ?? strings["Reminder_Now"];

    /// <summary>"Today (Mon, 7 Dec)" day header (spec 12 section 5.2).</summary>
    public string DayHeader(DateTimeOffset day, bool isToday) =>
        string.Format(Culture, strings[isToday ? "TrayCal_Today" : "TrayCal_Tomorrow"], day.ToString("ddd, d MMM", Culture));

    /// <summary>The attendee name, or "Unknown attendee".</summary>
    public string Name(CalendarAttendee attendee) => attendee.DisplayName() ?? strings["Reminder_UnknownAttendee"];

    private object Argument(object value) => value switch
    {
        ClockTime time => Time(time.Value),
        WeekdayName day => Culture.TextInfo.ToTitleCase(day.Value.ToLocalTime().ToString("dddd", Culture)),
        DayMonth date => date.Value.ToLocalTime().ToString("d MMM", Culture),
        _ => value,
    };
}
