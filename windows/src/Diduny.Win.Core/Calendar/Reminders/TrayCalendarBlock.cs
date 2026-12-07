namespace Diduny.Win.Core.Calendar.Reminders;

/// <summary>One entry of the tray calendar block (spec 12 section 5.2).</summary>
public abstract record TrayCalendarEntry
{
    public sealed record Timeline(CalendarTimeline Value) : TrayCalendarEntry;

    /// <summary>The current or next meeting. <see cref="Joinable"/>: the item itself joins (ten minutes before until the end).</summary>
    public sealed record NextMeeting(CalendarMeeting Meeting, bool Joinable) : TrayCalendarEntry;

    /// <summary>"Today (%@)" or "Tomorrow (%@)".</summary>
    public sealed record DayHeader(DateTimeOffset Day, bool IsToday) : TrayCalendarEntry;

    /// <summary>
    /// A meeting row. <see cref="Title"/> is null when names are hidden ("Meeting"). Ended rows are disabled and have no
    /// submenu; the current one is bold.
    /// </summary>
    public sealed record Row(CalendarMeeting Meeting, CalendarPhase Phase, string? Title, bool Tentative) : TrayCalendarEntry;

    /// <summary>"No upcoming meetings".</summary>
    public sealed record Empty : TrayCalendarEntry;
}

// Port of: StatusMenuBuilder.calendarItems, row, details and CalendarMenuLabel
// (Diduny/Features/MenuBar/MenuBarContentView.swift, Diduny/Features/Calendar/CalendarSettingsSection.swift)
public static class TrayCalendarBlock
{
    /// <summary>The block at the top of the tray menu, only when a calendar is connected.</summary>
    public static IReadOnlyList<TrayCalendarEntry> Build(bool connected, IEnumerable<CalendarMeeting> agendaMeetings, CalendarReminderPreferences preferences, DateTimeOffset now, TimeZoneInfo? zone = null)
    {
        ArgumentNullException.ThrowIfNull(agendaMeetings);
        ArgumentNullException.ThrowIfNull(preferences);
        zone ??= TimeZoneInfo.Local;
        var meetings = agendaMeetings.Where(m => preferences.ShowWithoutLink || m.MeetingUrl is not null).ToList();
        if (!connected && meetings.Count == 0)
        {
            return [];
        }

        var items = new List<TrayCalendarEntry> { new TrayCalendarEntry.Timeline(new CalendarTimeline(meetings, now, zone)) };
        var next = meetings.Where(m => m.End > now).OrderBy(m => m.Start).FirstOrDefault();
        if (next is not null)
        {
            items.Add(new TrayCalendarEntry.NextMeeting(next, next.IsJoinable(now)));
        }

        var today = CalendarMeetingRules.StartOf(CalendarMeetingRules.LocalDate(now, zone), zone);
        var agenda = CalendarMeetingRules.Agenda(meetings, now, zone).Where(d => preferences.ShowTomorrow || d.Day == today).ToList();
        if (agenda.Count == 0)
        {
            items.Add(new TrayCalendarEntry.Empty());
        }

        foreach (var day in agenda)
        {
            items.Add(new TrayCalendarEntry.DayHeader(day.Day, day.Day == today));
            items.AddRange(day.Meetings.Select(m => new TrayCalendarEntry.Row(
                m,
                m.Phase(now),
                preferences.HideNames ? null : RowTitle(m.Title),
                m.MyResponse is CalendarResponse.Tentative or CalendarResponse.Pending)));
        }

        return items;
    }

    /// <summary>Titles over 40 characters are cut to 39 and "…".</summary>
    public static string RowTitle(string title)
    {
        ArgumentNullException.ThrowIfNull(title);
        return title.Length > 40 ? title[..39] + "…" : title;
    }

    /// <summary>Up to four non-empty agenda lines, each over 60 characters cut to 59 and "…".</summary>
    public static IReadOnlyList<string> AgendaLines(string? notes) =>
        notes is null
            ? []
            : [.. notes.Split(["\r\n", "\n", "\r"], StringSplitOptions.None)
                .Where(l => l.Length > 0)
                .Take(4)
                .Select(l => l.Length > 60 ? l[..59] + "…" : l)];

    /// <summary>
    /// Port of: CalendarMenuLabel: the first current meeting when it starts within <paramref name="displayMinutes"/>; the
    /// tooltip reads "Diduny · &lt;title cut to 32&gt; · &lt;countdown&gt;" (spec 12 section 5.3).
    /// </summary>
    public static CalendarMeeting? TooltipMeeting(IReadOnlyList<CalendarMeeting> currentMeetings, int displayMinutes, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(currentMeetings);
        return currentMeetings.Count > 0 && (currentMeetings[0].Start - now).TotalSeconds <= displayMinutes * 60.0
            ? currentMeetings[0]
            : null;
    }

    /// <summary>The tooltip title: cut to 32 characters (Mac <c>prefix(32)</c>).</summary>
    public static string TooltipTitle(string title)
    {
        ArgumentNullException.ThrowIfNull(title);
        return title.Length > 32 ? title[..32] : title;
    }
}
