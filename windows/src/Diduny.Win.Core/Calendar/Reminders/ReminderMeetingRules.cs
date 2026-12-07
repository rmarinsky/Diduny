using System.Globalization;
using System.Text.RegularExpressions;

namespace Diduny.Win.Core.Calendar.Reminders;

// Port of: the CalendarMeeting rules the reminders, join and tray need (Diduny/Core/Calendar/CalendarMeeting.swift):
// canRemind, reminderKey, acknowledgementKey, isJoinURL, appURL, openTarget, statusLine, isJoinable, shortCountdown,
// scheduleLine, serviceName, attendeeSummary, phase, agenda, stopPromptDue, silenceStopHeld, pendingReminders.
// Stream A ports the same type for the providers (joinURL, cleanedNotes, match). OPEN-QUESTION (P7 integration): when
// both streams merge, keep one copy and point the other's callers at it.

/// <summary>A text from the resource file and its arguments; the app formats it (Core has no resources).</summary>
public sealed record CalendarText(string Key, params object[] Args)
{
    public bool Equals(CalendarText? other) => other is not null && Key == other.Key && Args.SequenceEqual(other.Args);

    public override int GetHashCode() => HashCode.Combine(Key, Args.Length);
}

/// <summary>A clock time; the app formats it in the UI culture's short time ("16:30", "4:30 PM").</summary>
public readonly record struct ClockTime(DateTimeOffset Value);

/// <summary>A wide weekday name ("Monday", «понеділок»).</summary>
public readonly record struct WeekdayName(DateTimeOffset Value);

/// <summary>A day and abbreviated month ("31 Oct", «31 жовт.»).</summary>
public readonly record struct DayMonth(DateTimeOffset Value);

/// <summary>Port of: CalendarTimeline.Phase.</summary>
public enum MeetingPhase
{
    Past,
    Current,
    Upcoming,
}

/// <summary>Port of: CalendarAgendaDay. <see cref="Day"/> is the local midnight.</summary>
public sealed record CalendarAgendaDay(DateTimeOffset Day, IReadOnlyList<CalendarMeeting> Meetings);

/// <summary>Port of: CalendarMeeting.OpenTarget.</summary>
public abstract record MeetingOpenTarget
{
    public sealed record App(Uri Link) : MeetingOpenTarget;

    /// <summary><see cref="BrowserKey"/> is the StartMenuInternet key; null opens the default browser.</summary>
    public sealed record Browser(Uri Link, string? BrowserKey) : MeetingOpenTarget;
}

public static class ReminderMeetingRules
{
    /// <summary>Port of: CalendarMeeting.canRemind.</summary>
    public static bool CanRemind(this CalendarMeeting meeting)
    {
        ArgumentNullException.ThrowIfNull(meeting);
        return !meeting.Cancelled && !meeting.Declined && !meeting.AllDay && meeting.End > meeting.Start;
    }

    /// <summary>Port of: CalendarMeeting.reminderKey: id + "|" + the start as Swift prints a Double ("1800000300.0").</summary>
    public static string ReminderKey(this CalendarMeeting meeting)
    {
        ArgumentNullException.ThrowIfNull(meeting);
        var seconds = (meeting.Start - DateTimeOffset.UnixEpoch).TotalSeconds;
        var text = seconds == Math.Floor(seconds) && Math.Abs(seconds) < 1e16
            ? seconds.ToString("0", CultureInfo.InvariantCulture) + ".0"
            : seconds.ToString("R", CultureInfo.InvariantCulture);
        return meeting.Id + "|" + text;
    }

    /// <summary>
    /// Port of: CalendarReminderLedger.acknowledgementKey. Moving the meeting or changing its link offers a dismissed
    /// meeting again; RSVP and note edits do not.
    /// </summary>
    public static string AcknowledgementKey(this CalendarMeeting meeting) => meeting.ReminderKey() + "|" + (meeting.MeetingUrl ?? string.Empty);

    /// <summary>Port of: CalendarMeeting.organizer.</summary>
    public static CalendarAttendee? Organizer(this CalendarMeeting meeting) => meeting?.Attendees?.FirstOrDefault(a => a.IsOrganizer);

    /// <summary>Port of: CalendarAttendee.displayName. Null means "Unknown attendee" (the app's text).</summary>
    public static string? DisplayName(this CalendarAttendee attendee)
    {
        ArgumentNullException.ThrowIfNull(attendee);
        return string.IsNullOrWhiteSpace(attendee.Name) ? attendee.Email : attendee.Name.Trim();
    }

    /// <summary>Port of: CalendarMeeting.isJoinURL: https only, no user or password, port 443 or none, known hosts and paths.</summary>
    public static bool IsJoinUrl(string? link)
    {
        if (link is null || !Uri.TryCreate(link, UriKind.Absolute, out var url))
        {
            return false;
        }

        if (!string.Equals(url.Scheme, "https", StringComparison.OrdinalIgnoreCase) || url.UserInfo.Length > 0
            || !(url.IsDefaultPort || url.Port == 443))
        {
            return false;
        }

        var host = url.Host.ToLowerInvariant();
        var path = url.AbsolutePath;
        if (host == "meet.google.com")
        {
            return Regex.IsMatch(path, "^/[a-z]{3}-[a-z]{4}-[a-z]{3}$", RegexOptions.CultureInvariant);
        }

        if (host is "teams.microsoft.com" or "teams.live.com" or "teams.cloud.microsoft")
        {
            return path.StartsWith("/l/meetup-join/", StringComparison.Ordinal) || path.StartsWith("/meet/", StringComparison.Ordinal);
        }

        if (host == "zoom.us" || host.EndsWith(".zoom.us", StringComparison.Ordinal))
        {
            return Regex.IsMatch(path, "^/(j|my|wc/join)/[^/]+", RegexOptions.CultureInvariant);
        }

        if (host == "webex.com" || host.EndsWith(".webex.com", StringComparison.Ordinal))
        {
            return path.StartsWith("/meet/", StringComparison.Ordinal) || path.Contains("/j.php", StringComparison.Ordinal)
                || path.Contains("/join/", StringComparison.Ordinal);
        }

        return host switch
        {
            "app.slack.com" => path.StartsWith("/huddle/", StringComparison.Ordinal),
            "facetime.apple.com" => path.StartsWith("/join", StringComparison.Ordinal),
            "whereby.com" => Regex.IsMatch(path, "^/[A-Za-z0-9][A-Za-z0-9-]*$", RegexOptions.CultureInvariant),
            "chime.aws" => Regex.IsMatch(path, "^/[0-9]{10}$", RegexOptions.CultureInvariant),
            "meet.jit.si" => path.Length > 1,
            _ => false,
        };
    }

    /// <summary>Port of: CalendarMeeting.serviceName(for:).</summary>
    public static string? ServiceName(string? link)
    {
        if (link is null || !Uri.TryCreate(link, UriKind.Absolute, out var url) || url.Host.Length == 0)
        {
            return null;
        }

        var host = url.Host.ToLowerInvariant();
        if (host == "meet.google.com")
        {
            return "Google Meet";
        }

        if (host.StartsWith("teams.", StringComparison.Ordinal))
        {
            return "Microsoft Teams";
        }

        if (host == "zoom.us" || host.EndsWith(".zoom.us", StringComparison.Ordinal))
        {
            return "Zoom";
        }

        if (host == "webex.com" || host.EndsWith(".webex.com", StringComparison.Ordinal))
        {
            return "Webex";
        }

        return host switch
        {
            "meet.jit.si" => "Jitsi Meet",
            "app.slack.com" => "Slack huddle",
            "facetime.apple.com" => "FaceTime",
            "whereby.com" => "Whereby",
            "chime.aws" => "Amazon Chime",
            _ => null,
        };
    }

    /// <summary>Port of: CalendarMeeting.appURL(for:). Personal Zoom rooms have no app form.</summary>
    public static Uri? AppUrl(Uri url)
    {
        ArgumentNullException.ThrowIfNull(url);
        var host = url.Host.ToLowerInvariant();
        if (host == "zoom.us" || host.EndsWith(".zoom.us", StringComparison.Ordinal))
        {
            var parts = url.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length < 2 || parts[0] != "j")
            {
                return null;
            }

            var query = "action=join&confno=" + Uri.EscapeDataString(parts[1]);
            if (QueryValue(url, "pwd") is { } password)
            {
                query += "&pwd=" + Uri.EscapeDataString(password);
            }

            return new Uri("zoommtg://zoom.us/join?" + query);
        }

        if (host == "teams.microsoft.com"
            && (url.AbsolutePath.StartsWith("/l/meetup-join/", StringComparison.Ordinal) || url.AbsolutePath.StartsWith("/meet/", StringComparison.Ordinal)))
        {
            var link = url.OriginalString;
            var index = link.IndexOf("teams.microsoft.com", StringComparison.OrdinalIgnoreCase);
            return index < 0 ? null : new Uri("msteams:" + link[(index + "teams.microsoft.com".Length)..]);
        }

        return null;
    }

    /// <summary>Port of: CalendarMeeting.openTarget(for:configuration:appInstalled:).</summary>
    public static MeetingOpenTarget OpenTarget(Uri url, bool openInApps, string? browserKey, Func<Uri, bool> appInstalled)
    {
        ArgumentNullException.ThrowIfNull(appInstalled);
        if (openInApps && AppUrl(url) is { } app && appInstalled(app))
        {
            return new MeetingOpenTarget.App(app);
        }

        return new MeetingOpenTarget.Browser(url, browserKey);
    }

    /// <summary>
    /// Port of: CalendarMeeting.statusLine(now:calendar:). The unit follows the distance: "Starts in 12 min",
    /// "Starts in 1 h 20 min", "Today at 18:00", "Tomorrow at 9:00", "Monday at 9:00", "31 Oct at 9:00"; while running
    /// "Started 6 min ago · ends 16:30".
    /// </summary>
    public static CalendarText StatusLine(this CalendarMeeting meeting, DateTimeOffset now, TimeZoneInfo? zone = null)
    {
        ArgumentNullException.ThrowIfNull(meeting);
        zone ??= TimeZoneInfo.Local;
        var seconds = (meeting.Start - now).TotalSeconds;
        if (Math.Abs(seconds) < 60)
        {
            return new("Reminder_StartingNow");
        }

        if (seconds < 0)
        {
            return new("Reminder_StartedAgo", (int)Math.Floor(-seconds / 60), new ClockTime(meeting.End));
        }

        var minutes = (int)Math.Ceiling(seconds / 60);
        if (minutes < 60)
        {
            return new("Reminder_StartsInMinutes", minutes);
        }

        if (minutes < 180)
        {
            return minutes % 60 == 0
                ? new("Reminder_StartsInHours", minutes / 60)
                : new("Reminder_StartsInHoursMinutes", minutes / 60, minutes % 60);
        }

        var days = (LocalDay(meeting.Start, zone) - LocalDay(now, zone)).Days;
        return days switch
        {
            0 => new("Reminder_TodayAt", new ClockTime(meeting.Start)),
            1 => new("Reminder_TomorrowAt", new ClockTime(meeting.Start)),
            >= 2 and < 7 => new("Reminder_WeekdayAt", new WeekdayName(meeting.Start), new ClockTime(meeting.Start)),
            _ => new("Reminder_DateAt", new DayMonth(meeting.Start), new ClockTime(meeting.Start)),
        };
    }

    /// <summary>Port of: CalendarMeeting.isJoinable(now:): from ten minutes before the start until the end.</summary>
    public static bool IsJoinable(this CalendarMeeting meeting, DateTimeOffset now) =>
        (meeting.Start - now).TotalSeconds <= 600 && meeting.End > now;

    /// <summary>Port of: CalendarMeeting.shortCountdown(now:): "12m", "1h", "1h 20m"; null means "Now" (the app's text).</summary>
    public static string? ShortCountdown(this CalendarMeeting meeting, DateTimeOffset now)
    {
        if (meeting.Start <= now)
        {
            return null;
        }

        var minutes = (int)Math.Ceiling((meeting.Start - now).TotalSeconds / 60);
        return minutes < 60 ? $"{minutes}m" : minutes % 60 == 0 ? $"{minutes / 60}h" : $"{minutes / 60}h {minutes % 60}m";
    }

    /// <summary>Port of: CalendarMeeting.scheduleLine's parts: the service, start, end and length in minutes.</summary>
    public static (string? Service, DateTimeOffset Start, DateTimeOffset End, int Minutes) ScheduleParts(this CalendarMeeting meeting) =>
        (ServiceName(meeting.MeetingUrl), meeting.Start, meeting.End, (int)Math.Round((meeting.End - meeting.Start).TotalMinutes, MidpointRounding.AwayFromZero));

    /// <summary>Port of: CalendarMeeting.attendeeSummary: "5 people · 2 accepted · 1 maybe · 1 declined · 2 no response".</summary>
    public static IReadOnlyList<CalendarText> AttendeeSummary(IReadOnlyList<CalendarAttendee> attendees)
    {
        ArgumentNullException.ThrowIfNull(attendees);
        int Count(CalendarResponse response) => attendees.Count(a => a.Response == response);
        var waiting = Count(CalendarResponse.Pending) + Count(CalendarResponse.Unknown);
        var parts = new List<CalendarText> { new("Reminder_People", attendees.Count) };
        if (Count(CalendarResponse.Accepted) is > 0 and var accepted)
        {
            parts.Add(new("Reminder_Accepted", accepted));
        }

        if (Count(CalendarResponse.Tentative) is > 0 and var maybe)
        {
            parts.Add(new("Reminder_Maybe", maybe));
        }

        if (Count(CalendarResponse.Declined) is > 0 and var declined)
        {
            parts.Add(new("Reminder_DeclinedCount", declined));
        }

        if (waiting > 0)
        {
            parts.Add(new("Reminder_NoResponse", waiting));
        }

        return parts;
    }

    /// <summary>Port of: CalendarMeeting.phase(at:).</summary>
    public static MeetingPhase Phase(this CalendarMeeting meeting, DateTimeOffset now) =>
        meeting.End <= now ? MeetingPhase.Past : meeting.Start <= now ? MeetingPhase.Current : MeetingPhase.Upcoming;

    /// <summary>Port of: CalendarMeeting.agenda: today keeps its ended meetings; tomorrow lists only meetings that start on it.</summary>
    public static IReadOnlyList<CalendarAgendaDay> Agenda(IEnumerable<CalendarMeeting> meetings, DateTimeOffset now, TimeZoneInfo? zone = null)
    {
        zone ??= TimeZoneInfo.Local;
        var list = meetings.ToList();
        var today = LocalMidnight(now, zone);
        var result = new List<CalendarAgendaDay>();
        for (var offset = 0; offset < 2; offset++)
        {
            var day = LocalMidnight(today.AddDays(offset).AddHours(12), zone);
            var next = LocalMidnight(day.AddDays(1).AddHours(12), zone);
            var items = list.Where(m => m.CanRemind() && m.Start < next && m.End > day && (offset == 0 || m.Start >= day))
                .OrderBy(m => m.Start)
                .ToList();
            if (items.Count > 0)
            {
                result.Add(new CalendarAgendaDay(day, items));
            }
        }

        return result;
    }

    /// <summary>
    /// Port of: CalendarMeeting.stopPromptDue: a minute after the linked meeting's end, once per recording, not while the
    /// call goes on.
    /// </summary>
    public static bool StopPromptDue(CalendarMeeting? meeting, Guid? recordingId, IReadOnlySet<Guid> offered, DateTimeOffset now, bool callActive = false)
    {
        ArgumentNullException.ThrowIfNull(offered);
        if (meeting is null || recordingId is not { } id || offered.Contains(id) || callActive)
        {
            return false;
        }

        return now >= meeting.End.AddSeconds(60);
    }

    /// <summary>Port of: CalendarMeeting.silenceStopHeld: "Stop after silence" waits while the meeting goes on.</summary>
    public static bool SilenceStopHeld(CalendarMeeting? meeting, bool callActive, DateTimeOffset now)
    {
        if (callActive)
        {
            return true;
        }

        return meeting is not null && now < meeting.End;
    }

    /// <summary>Port of: CalendarMeeting.pendingReminders: shown and new meetings that the fresh read still has.</summary>
    public static IReadOnlyList<CalendarMeeting> PendingReminders(IEnumerable<CalendarMeeting> existing, IEnumerable<CalendarMeeting> incoming, IEnumerable<CalendarMeeting> current)
    {
        var keys = existing.Concat(incoming).Select(m => m.ReminderKey()).ToHashSet(StringComparer.Ordinal);
        return [.. current.Where(m => keys.Contains(m.ReminderKey())).OrderBy(m => m.Start)];
    }

    /// <summary>The local midnight of <paramref name="time"/>'s day, as an instant.</summary>
    public static DateTimeOffset LocalMidnight(DateTimeOffset time, TimeZoneInfo zone)
    {
        ArgumentNullException.ThrowIfNull(zone);
        var local = TimeZoneInfo.ConvertTime(time, zone);
        var midnight = local.Date;
        return new DateTimeOffset(midnight, zone.GetUtcOffset(midnight));
    }

    private static DateTime LocalDay(DateTimeOffset time, TimeZoneInfo zone) => TimeZoneInfo.ConvertTime(time, zone).Date;

    private static string? QueryValue(Uri url, string name)
    {
        foreach (var pair in url.Query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var index = pair.IndexOf('=', StringComparison.Ordinal);
            var key = index < 0 ? pair : pair[..index];
            if (Uri.UnescapeDataString(key) == name)
            {
                return index < 0 ? string.Empty : Uri.UnescapeDataString(pair[(index + 1)..]);
            }
        }

        return null;
    }
}
