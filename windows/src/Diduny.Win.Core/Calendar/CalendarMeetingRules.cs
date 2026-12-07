using System.Globalization;
using System.Text.RegularExpressions;

namespace Diduny.Win.Core.Calendar;

// Port of: CalendarMeeting extensions (Diduny/Core/Calendar/CalendarMeeting.swift)
/// <summary>
/// The pure rules of a calendar meeting (spec 12 section 2.4). UI strings come from a resource lookup
/// (<c>Func&lt;string, string&gt;</c>: key → text with {0}/{1} placeholders), so Core holds no UI text.
/// </summary>
public static partial class CalendarMeetingRules
{
    /// <summary>Mac: "Untitled event" (not localized) when a provider gives no title.</summary>
    public const string UntitledEvent = "Untitled event";

    private static readonly string[] Boilerplate =
    [
        "microsoft teams meeting", "join zoom meeting", "join with google meet", "join on your computer",
        "-::~:~::~", "click here to join the meeting",
    ];

    /// <summary>Line breaks of Swift <c>CharacterSet.newlines</c>.</summary>
    private static readonly string[] LineBreaks = [new string([(char)0x0D, (char)0x0A]), .. new[] { 0x0A, 0x0D, 0x2028, 0x2029, 0x85, 0x0B, 0x0C }.Select(c => ((char)c).ToString())];

    private static readonly (string Entity, string Value)[] Entities =
    [
        ("&nbsp;", " "), ("&lt;", "<"), ("&gt;", ">"), ("&quot;", "\""), ("&#39;", "'"), ("&amp;", "&"),
    ];

    /// <summary>Port of: CalendarMeeting.reminderKey: <c>id|startEpoch</c>, the epoch as Swift prints a Double.</summary>
    public static string ReminderKey(this CalendarMeeting meeting) => meeting.Id + "|" + SwiftDouble(meeting.Start.ToUnixTimeMilliseconds() / 1000.0);

    /// <summary>Port of: CalendarReminderLedger.acknowledgementKey: moving the meeting or changing its link re-arms it.</summary>
    public static string AcknowledgementKey(this CalendarMeeting meeting) => meeting.ReminderKey() + "|" + (meeting.MeetingUrl ?? string.Empty);

    public static bool CanRemind(this CalendarMeeting meeting) =>
        !meeting.Cancelled && !meeting.Declined && !meeting.AllDay && meeting.End > meeting.Start;

    public static CalendarAttendee? Organizer(this CalendarMeeting meeting) => meeting.Attendees?.FirstOrDefault(a => a.IsOrganizer);

    /// <summary>Port of: CalendarAttendee.displayName.</summary>
    public static string DisplayName(this CalendarAttendee attendee, Func<string, string> text) =>
        NilIfBlank(attendee.Name) ?? attendee.Email ?? text("Calendar_UnknownAttendee");

    /// <summary>Port of: String.nilIfBlank.</summary>
    public static string? NilIfBlank(string? value)
    {
        var trimmed = value?.Trim();
        return string.IsNullOrEmpty(trimmed) ? null : trimmed;
    }

    /// <summary>Port of: CalendarMeeting.cleanedNotes: markup removed and the provider's join block cut off.</summary>
    public static string? CleanedNotes(string? notes)
    {
        if (notes is null)
        {
            return null;
        }

        var text = BreakTags().Replace(notes, "\n");
        // Only HTML tags: plain-text invites put emails and links in angle brackets.
        text = HtmlTags().Replace(text, string.Empty);
        foreach (var (entity, value) in Entities)
        {
            text = text.Replace(entity, value, StringComparison.Ordinal);
        }

        var kept = new List<string>();
        foreach (var line in text.Split(LineBreaks, StringSplitOptions.None))
        {
            var trimmed = line.Trim(' ', '\t');
            var lower = trimmed.ToLowerInvariant();
            if (Boilerplate.Any(b => lower.StartsWith(b, StringComparison.Ordinal)) || RuleLine().IsMatch(trimmed))
            {
                break;
            }

            kept.Add(trimmed);
        }

        var joined = ManyNewlines().Replace(string.Join("\n", kept), "\n\n");
        return NilIfBlank(joined);
    }

    /// <summary>
    /// Port of: CalendarMeeting.joinURL(in:). Win: an http(s) token regex instead of NSDataDetector. Outlook can append
    /// <c>&lt;Safe Links URL&gt;</c>; only that known suffix is trimmed, queries are never decoded.
    /// </summary>
    public static string? JoinUrl(string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return null;
        }

        foreach (Match match in LinkToken().Matches(text))
        {
            var value = match.Value.TrimEnd('.', ',', ';', ':', '!', '?', ')', ']', '}', '\'', '"');
            if (!IsJoinUrl(value))
            {
                continue;
            }

            var suffix = SafeLinksSuffix().Match(value);
            if (!suffix.Success)
            {
                return value;
            }

            var clean = value[..suffix.Index];
            if (IsJoinUrl(clean))
            {
                return clean;
            }
        }

        return null;
    }

    /// <summary>Port of: CalendarMeeting.isJoinURL: https only, no user or password, port 443 or none, known hosts and paths.</summary>
    public static bool IsJoinUrl(string? url)
    {
        if (!TryParts(url, out var uri) || uri.Scheme != Uri.UriSchemeHttps || uri.UserInfo.Length > 0
            || (!uri.IsDefaultPort && uri.Port != 443) || uri.Host.Length == 0)
        {
            return false;
        }

        var host = uri.Host.ToLowerInvariant();
        var path = Uri.UnescapeDataString(uri.AbsolutePath);
        if (host == "meet.google.com")
        {
            return GoogleMeetPath().IsMatch(path);
        }

        if (host is "teams.microsoft.com" or "teams.live.com" or "teams.cloud.microsoft")
        {
            return path.StartsWith("/l/meetup-join/", StringComparison.Ordinal) || path.StartsWith("/meet/", StringComparison.Ordinal);
        }

        if (host == "zoom.us" || host.EndsWith(".zoom.us", StringComparison.Ordinal))
        {
            return ZoomPath().IsMatch(path);
        }

        if (host == "webex.com" || host.EndsWith(".webex.com", StringComparison.Ordinal))
        {
            return path.StartsWith("/meet/", StringComparison.Ordinal) || path.Contains("/j.php", StringComparison.Ordinal) || path.Contains("/join/", StringComparison.Ordinal);
        }

        return host switch
        {
            "app.slack.com" => path.StartsWith("/huddle/", StringComparison.Ordinal),
            "facetime.apple.com" => path.StartsWith("/join", StringComparison.Ordinal),
            "whereby.com" => WherebyPath().IsMatch(path),
            "chime.aws" => ChimePath().IsMatch(path),
            _ => host == "meet.jit.si" && path.Length > 1,
        };
    }

    /// <summary>Port of: CalendarMeeting.serviceName(for:).</summary>
    public static string? ServiceName(string? url)
    {
        if (!TryParts(url, out var uri) || uri.Host.Length == 0)
        {
            return null;
        }

        var host = uri.Host.ToLowerInvariant();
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

    /// <summary>Port of: CalendarMeeting.appURL(for:): the desktop-app form of a Zoom or Teams link. Personal Zoom rooms have none.</summary>
    public static string? AppUrl(string url)
    {
        if (!TryParts(url, out var uri) || uri.Host.Length == 0)
        {
            return null;
        }

        var host = uri.Host.ToLowerInvariant();
        if (host == "zoom.us" || host.EndsWith(".zoom.us", StringComparison.Ordinal))
        {
            var parts = uri.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length < 2 || parts[0] != "j")
            {
                return null;
            }

            var app = "zoommtg://zoom.us/join?action=join&confno=" + parts[1];
            var password = uri.Query.TrimStart('?').Split('&')
                .Select(p => p.Split('=', 2))
                .FirstOrDefault(p => p[0] == "pwd" && p.Length == 2);
            return password is null ? app : app + "&pwd=" + password[1];
        }

        if (host == "teams.microsoft.com"
            && (uri.AbsolutePath.StartsWith("/l/meetup-join/", StringComparison.Ordinal) || uri.AbsolutePath.StartsWith("/meet/", StringComparison.Ordinal)))
        {
            var index = url.IndexOf("teams.microsoft.com", StringComparison.OrdinalIgnoreCase);
            return index < 0 ? null : "msteams:" + url[(index + "teams.microsoft.com".Length)..];
        }

        return null;
    }

    /// <summary>
    /// Port of: CalendarMeeting.openTarget: Zoom and Teams open in their apps when asked and installed; everything else
    /// in the chosen browser (Win: the <c>StartMenuInternet</c> key name, null = the default browser).
    /// </summary>
    public static CalendarOpenTarget OpenTarget(string url, CalendarConfiguration configuration, Func<string, bool> appInstalled)
    {
        if (configuration.OpenInApps && AppUrl(url) is { } app && appInstalled(app))
        {
            return new CalendarOpenTarget(true, app, null);
        }

        return new CalendarOpenTarget(false, url, configuration.BrowserBundleId);
    }

    /// <summary>
    /// Port of: CalendarMeeting.statusLine: "Starts in 12 min", "Starts in 1 h 20 min", "Today at 18:00", "Tomorrow at
    /// 9:00", "Monday at 9:00", "31 Oct at 9:00"; while running "Started 6 min ago · ends 16:30".
    /// </summary>
    public static string StatusLine(this CalendarMeeting meeting, DateTimeOffset now, TimeZoneInfo timeZone, CultureInfo culture, Func<string, string> text)
    {
        string Time(DateTimeOffset date) => TimeZoneInfo.ConvertTime(date, timeZone).ToString(culture.DateTimeFormat.ShortTimePattern, culture);
        string Format(string key, params object[] args) => string.Format(culture, text(key), args);

        var seconds = (meeting.Start - now).TotalSeconds;
        if (Math.Abs(seconds) < 60)
        {
            return text("Calendar_StartingNow");
        }

        if (seconds < 0)
        {
            return Format("Calendar_StartedAgo", (int)Math.Floor(-seconds / 60), Time(meeting.End));
        }

        var minutes = (int)Math.Ceiling(seconds / 60);
        if (minutes < 60)
        {
            return Format("Calendar_StartsInMinutes", minutes);
        }

        if (minutes < 180)
        {
            return minutes % 60 == 0
                ? Format("Calendar_StartsInHours", minutes / 60)
                : Format("Calendar_StartsInHoursMinutes", minutes / 60, minutes % 60);
        }

        var days = (LocalDate(meeting.Start, timeZone) - LocalDate(now, timeZone)).Days;
        var local = TimeZoneInfo.ConvertTime(meeting.Start, timeZone);
        return days switch
        {
            0 => Format("Calendar_TodayAt", Time(meeting.Start)),
            1 => Format("Calendar_TomorrowAt", Time(meeting.Start)),
            >= 2 and < 7 => Format("Calendar_DayAt", local.ToString("dddd", culture), Time(meeting.Start)),
            _ => Format("Calendar_DayAt", local.ToString("d MMM", culture), Time(meeting.Start)),
        };
    }

    /// <summary>Port of: CalendarMeeting.isJoinable: from ten minutes before the start until the end.</summary>
    public static bool IsJoinable(this CalendarMeeting meeting, DateTimeOffset now) =>
        (meeting.Start - now).TotalSeconds <= 600 && meeting.End > now;

    /// <summary>Port of: CalendarMeeting.shortCountdown: "Now", "12m", "1h 20m".</summary>
    public static string ShortCountdown(this CalendarMeeting meeting, DateTimeOffset now, Func<string, string> text)
    {
        if (meeting.Start <= now)
        {
            return text("Calendar_Now");
        }

        var minutes = (int)Math.Ceiling((meeting.Start - now).TotalSeconds / 60);
        return minutes < 60
            ? string.Create(CultureInfo.InvariantCulture, $"{minutes}m")
            : minutes % 60 == 0
                ? string.Create(CultureInfo.InvariantCulture, $"{minutes / 60}h")
                : string.Create(CultureInfo.InvariantCulture, $"{minutes / 60}h {minutes % 60}m");
    }

    /// <summary>Port of: CalendarMeeting.scheduleLine: "Google Meet · 16:00 – 16:30 (30 min)".</summary>
    public static string ScheduleLine(this CalendarMeeting meeting, TimeZoneInfo timeZone, CultureInfo culture, Func<string, string> text)
    {
        string Time(DateTimeOffset date) => TimeZoneInfo.ConvertTime(date, timeZone).ToString(culture.DateTimeFormat.ShortTimePattern, culture);
        var minutes = (int)Math.Round((meeting.End - meeting.Start).TotalMinutes, MidpointRounding.AwayFromZero);
        var time = Time(meeting.Start) + " – " + Time(meeting.End) + " " + string.Format(culture, text("Calendar_DurationMinutes"), minutes);
        return ServiceName(meeting.MeetingUrl) is { } service ? service + " · " + time : time;
    }

    /// <summary>Port of: CalendarMeeting.attendeeSummary: "5 people · 2 accepted · 1 declined · 2 no response".</summary>
    public static string AttendeeSummary(IReadOnlyList<CalendarAttendee> attendees, CultureInfo culture, Func<string, string> text)
    {
        int Count(CalendarResponse response) => attendees.Count(a => a.Response == response);
        string Format(string key, int value) => string.Format(culture, text(key), value);
        var waiting = Count(CalendarResponse.Pending) + Count(CalendarResponse.Unknown);
        var parts = new List<string> { Format("Calendar_People", attendees.Count) };
        if (Count(CalendarResponse.Accepted) > 0)
        {
            parts.Add(Format("Calendar_Accepted", Count(CalendarResponse.Accepted)));
        }

        if (Count(CalendarResponse.Tentative) > 0)
        {
            parts.Add(Format("Calendar_Maybe", Count(CalendarResponse.Tentative)));
        }

        if (Count(CalendarResponse.Declined) > 0)
        {
            parts.Add(Format("Calendar_Declined", Count(CalendarResponse.Declined)));
        }

        if (waiting > 0)
        {
            parts.Add(Format("Calendar_NoResponse", waiting));
        }

        return string.Join(" · ", parts);
    }

    /// <summary>
    /// Port of: CalendarMeeting.stopPromptDue: a minute after a linked meeting's end Diduny offers to stop the recording,
    /// once per recording; not while the call goes on.
    /// </summary>
    public static bool StopPromptDue(CalendarMeeting? meeting, Guid? recordingId, IReadOnlySet<Guid> offered, DateTimeOffset now, bool callActive = false)
    {
        if (meeting is null || recordingId is not { } id || offered.Contains(id) || callActive)
        {
            return false;
        }

        return now >= meeting.End.AddSeconds(60);
    }

    /// <summary>Port of: CalendarMeeting.silenceStopHeld: "Stop after silence" waits while the call or the linked meeting goes on.</summary>
    public static bool SilenceStopHeld(CalendarMeeting? meeting, bool callActive, DateTimeOffset now)
    {
        if (callActive)
        {
            return true;
        }

        return meeting is not null && now < meeting.End;
    }

    /// <summary>Port of: CalendarMeeting.phase(at:).</summary>
    public static CalendarPhase Phase(this CalendarMeeting meeting, DateTimeOffset now) =>
        meeting.End <= now ? CalendarPhase.Past : meeting.Start <= now ? CalendarPhase.Current : CalendarPhase.Upcoming;

    /// <summary>Port of: CalendarMeeting.agenda: today keeps its ended meetings; tomorrow lists only meetings that start on it.</summary>
    public static IReadOnlyList<CalendarAgendaDay> Agenda(IEnumerable<CalendarMeeting> meetings, DateTimeOffset now, TimeZoneInfo timeZone)
    {
        var list = meetings.ToList();
        var result = new List<CalendarAgendaDay>();
        var today = LocalDate(now, timeZone);
        for (var offset = 0; offset < 2; offset++)
        {
            var day = StartOf(today.AddDays(offset), timeZone);
            var next = StartOf(today.AddDays(offset + 1), timeZone);
            var items = list
                .Where(m => m.CanRemind() && m.Start < next && m.End > day && (offset == 0 || m.Start >= day))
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
    /// Port of: CalendarMeeting.match: an event fits when it covers at least half of the recording or the recording
    /// covers at least half of it; two fits within 20 points of each other are ambiguous.
    /// </summary>
    public static CalendarRecordingMatch Match(DateTimeOffset recordingStart, DateTimeOffset recordingEnd, IEnumerable<CalendarMeeting> events)
    {
        var length = (recordingEnd - recordingStart).TotalSeconds;
        if (length <= 0)
        {
            return CalendarRecordingMatch.None;
        }

        var scored = events
            .Where(e => !e.AllDay && !e.Cancelled && !e.Declined && e.End > e.Start)
            .Select(e =>
            {
                var overlap = ((recordingEnd < e.End ? recordingEnd : e.End) - (recordingStart > e.Start ? recordingStart : e.Start)).TotalSeconds;
                var score = overlap > 0 ? Math.Max(overlap / length, overlap / (e.End - e.Start).TotalSeconds) : 0;
                return (Event: e, Overlap: overlap, Score: score);
            })
            .Where(x => x.Overlap > 0 && x.Score >= 0.5)
            .OrderByDescending(x => x.Score)
            .ToList();
        if (scored.Count == 0)
        {
            return CalendarRecordingMatch.None;
        }

        var best = scored[0];
        var close = scored.Where(x => best.Score - x.Score < 0.2).Select(x => x.Event).ToList();
        return close.Count == 1
            ? CalendarRecordingMatch.Linked(best.Event)
            : CalendarRecordingMatch.Ambiguous([.. close.OrderBy(e => e.Start)]);
    }

    /// <summary>Port of: CalendarMeeting.findEvents: events within 15 minutes of a recording; a failed read is not "no events".</summary>
    public static async Task<CalendarEventSearch> FindEventsAsync(
        DateTimeOffset recordingStart,
        DateTimeOffset recordingEnd,
        Func<DateTimeOffset, DateTimeOffset, Task<IReadOnlyList<CalendarMeeting>>> read)
    {
        IReadOnlyList<CalendarMeeting> events;
        try
        {
            events = await read(recordingStart.AddSeconds(-3600), recordingEnd.AddSeconds(3600)).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return CalendarEventSearch.ReadFailed;
        }

        var overlapping = events
            .Where(e => !e.AllDay && e.End > recordingStart.AddSeconds(-900) && e.Start < recordingEnd.AddSeconds(900))
            .OrderBy(e => e.Start)
            .ToList();
        return overlapping.Count == 0 ? CalendarEventSearch.NoOverlap : CalendarEventSearch.Found(overlapping);
    }

    /// <summary>Port of: CalendarMeeting.pendingReminders.</summary>
    public static IReadOnlyList<CalendarMeeting> PendingReminders(IEnumerable<CalendarMeeting> existing, IEnumerable<CalendarMeeting> incoming, IEnumerable<CalendarMeeting> current)
    {
        var keys = existing.Concat(incoming).Select(m => m.ReminderKey()).ToHashSet(StringComparer.Ordinal);
        return [.. current.Where(m => keys.Contains(m.ReminderKey())).OrderBy(m => m.Start)];
    }

    /// <summary>The calendar day of <paramref name="instant"/> in <paramref name="timeZone"/>.</summary>
    public static DateTime LocalDate(DateTimeOffset instant, TimeZoneInfo timeZone) => TimeZoneInfo.ConvertTime(instant, timeZone).Date;

    /// <summary>Local midnight of <paramref name="date"/> in <paramref name="timeZone"/> as an instant.</summary>
    public static DateTimeOffset StartOf(DateTime date, TimeZoneInfo timeZone)
    {
        var local = DateTime.SpecifyKind(date.Date, DateTimeKind.Unspecified);
        while (timeZone.IsInvalidTime(local))
        {
            local = local.AddMinutes(30);
        }

        return new DateTimeOffset(local, timeZone.GetUtcOffset(local));
    }

    /// <summary>Swift <c>String(Double)</c>: "1800000300.0" for a whole number, else the shortest round-trip form.</summary>
    internal static string SwiftDouble(double value)
    {
        var text = value.ToString("R", CultureInfo.InvariantCulture);
        return text.Contains('.', StringComparison.Ordinal) || text.Contains('E', StringComparison.Ordinal) ? text : text + ".0";
    }

    private static bool TryParts(string? url, out Uri uri)
    {
        uri = null!;
        return !string.IsNullOrEmpty(url) && Uri.TryCreate(url, UriKind.Absolute, out uri!) && (uri.Scheme == Uri.UriSchemeHttps || uri.Scheme == Uri.UriSchemeHttp);
    }

    [GeneratedRegex(@"(?i)<br\s*/?>|</p>|</div>|</li>")]
    private static partial Regex BreakTags();

    [GeneratedRegex(@"(?i)</?(?:a|b|blockquote|body|br|code|div|em|font|h[1-6]|head|hr|html|i|img|li|meta|ol|p|pre|small|span|strong|style|sub|sup|table|tbody|td|th|thead|tr|u|ul)(?=[\s/>])[^>]*>")]
    private static partial Regex HtmlTags();

    [GeneratedRegex(@"^[_\-─━=]{10,}$")]
    private static partial Regex RuleLine();

    [GeneratedRegex(@"\n{3,}")]
    private static partial Regex ManyNewlines();

    [GeneratedRegex(@"(?i)https?://[^\s<>""]+")]
    private static partial Regex LinkToken();

    [GeneratedRegex(@"(?i)(?:%3c|&lt;|<)https://(?:[a-z0-9-]+\.)*safelinks\.protection\.outlook\.com(?:[/?#]|$)")]
    private static partial Regex SafeLinksSuffix();

    [GeneratedRegex("^/[a-z]{3}-[a-z]{4}-[a-z]{3}$")]
    private static partial Regex GoogleMeetPath();

    [GeneratedRegex("^/(j|my|wc/join)/[^/]+")]
    private static partial Regex ZoomPath();

    [GeneratedRegex("^/[A-Za-z0-9][A-Za-z0-9-]*$")]
    private static partial Regex WherebyPath();

    [GeneratedRegex("^/[0-9]{10}$")]
    private static partial Regex ChimePath();
}

/// <summary>Port of: CalendarMeeting.OpenTarget: an app link, or a browser link with the chosen browser (null = default).</summary>
public sealed record CalendarOpenTarget(bool IsApp, string Url, string? Browser);

/// <summary>Port of: CalendarTimeline.Phase.</summary>
public enum CalendarPhase
{
    Past,
    Current,
    Upcoming,
}

/// <summary>Port of: CalendarAgendaDay.</summary>
public sealed record CalendarAgendaDay(DateTimeOffset Day, IReadOnlyList<CalendarMeeting> Meetings);

/// <summary>Port of: CalendarRecordingMatch: none, linked to one event, or ambiguous between close fits.</summary>
public sealed record CalendarRecordingMatch
{
    private CalendarRecordingMatch(CalendarMeeting? meeting, IReadOnlyList<CalendarMeeting> candidates)
    {
        Meeting = meeting;
        Candidates = candidates;
    }

    public static CalendarRecordingMatch None { get; } = new(null, []);

    public CalendarMeeting? Meeting { get; }

    public IReadOnlyList<CalendarMeeting> Candidates { get; }

    public bool IsNone => Meeting is null && Candidates.Count == 0;

    public static CalendarRecordingMatch Linked(CalendarMeeting meeting) => new(meeting, []);

    public static CalendarRecordingMatch Ambiguous(IReadOnlyList<CalendarMeeting> candidates) => new(null, candidates);
}

/// <summary>Port of: CalendarEventSearch: found events, no overlap, or the read failed.</summary>
public sealed record CalendarEventSearch
{
    private CalendarEventSearch(bool failed, IReadOnlyList<CalendarMeeting> events)
    {
        IsReadFailed = failed;
        Events = events;
    }

    public static CalendarEventSearch NoOverlap { get; } = new(false, []);

    public static CalendarEventSearch ReadFailed { get; } = new(true, []);

    public bool IsReadFailed { get; }

    public IReadOnlyList<CalendarMeeting> Events { get; }

    public static CalendarEventSearch Found(IReadOnlyList<CalendarMeeting> events) => new(false, events);
}

/// <summary>Port of: CalendarJoinDecision cases.</summary>
public enum CalendarJoinDecisionKind
{
    JoinOnly,
    RecordingUnavailable,
    OpenFailed,
    StartRecording,
    LinkExisting,
    SignInRequired,
}

// Port of: CalendarJoinDecision (Diduny/Core/Calendar/CalendarMeeting.swift)
/// <summary><see cref="Show"/> is <c>showLibrary</c> for StartRecording / LinkExisting and <c>showAccount</c> for SignInRequired.</summary>
public readonly record struct CalendarJoinDecision(CalendarJoinDecisionKind Kind, bool Show = false)
{
    public static CalendarJoinDecision Resolve(bool record, bool openingSucceeded, bool alreadyRecording, bool busy, bool isSignedIn = true, bool hasMeetingUrl = true)
    {
        if (!openingSucceeded)
        {
            return new(CalendarJoinDecisionKind.OpenFailed);
        }

        if (!record)
        {
            return new(CalendarJoinDecisionKind.JoinOnly);
        }

        if (!isSignedIn)
        {
            return new(CalendarJoinDecisionKind.SignInRequired, !hasMeetingUrl);
        }

        if (alreadyRecording)
        {
            return new(CalendarJoinDecisionKind.LinkExisting, !hasMeetingUrl);
        }

        return busy ? new(CalendarJoinDecisionKind.RecordingUnavailable) : new(CalendarJoinDecisionKind.StartRecording, !hasMeetingUrl);
    }
}

// Port of: CalendarTimeline (Diduny/Core/Calendar/CalendarMeeting.swift)
/// <summary>
/// Positions are fractions of an eight-hour window starting two hours before the current hour. Overlapping meetings go
/// to separate lanes; each meeting takes the first lane free at its start.
/// </summary>
public sealed class CalendarTimeline
{
    public CalendarTimeline(IEnumerable<CalendarMeeting> meetings, DateTimeOffset now, TimeZoneInfo timeZone)
    {
        var local = TimeZoneInfo.ConvertTime(now, timeZone);
        var hourStart = new DateTimeOffset(local.Year, local.Month, local.Day, local.Hour, 0, 0, local.Offset);
        var start = hourStart.AddHours(-2);
        var span = TimeSpan.FromHours(8).TotalSeconds;
        double Position(DateTimeOffset date) => Math.Min(1, Math.Max(0, (date - start).TotalSeconds / span));
        Hours = [.. Enumerable.Range(0, 9).Select(i => new CalendarTimelineHour(TimeZoneInfo.ConvertTime(start.AddHours(i), timeZone).Hour, i / 8.0))];
        Now = Position(now);
        var laneEnds = new List<DateTimeOffset>();
        var end = start.AddSeconds(span);
        Segments = [.. meetings
            .Where(m => m.CanRemind() && m.End > start && m.Start < end)
            .OrderBy(m => m.Start)
            .Select(m =>
            {
                var lane = laneEnds.FindIndex(e => e <= m.Start);
                if (lane < 0)
                {
                    lane = laneEnds.Count;
                    laneEnds.Add(m.End);
                }
                else
                {
                    laneEnds[lane] = m.End;
                }

                return new CalendarTimelineSegment(m.Id, Position(m.Start), Position(m.End), m.Phase(now), m.Title, lane);
            })];
    }

    public IReadOnlyList<CalendarTimelineHour> Hours { get; }

    public double Now { get; }

    public IReadOnlyList<CalendarTimelineSegment> Segments { get; }

    public int Lanes => (Segments.Count == 0 ? 0 : Segments.Max(s => s.Lane)) + 1;
}

public sealed record CalendarTimelineHour(int Hour, double Position);

public sealed record CalendarTimelineSegment(string Id, double From, double To, CalendarPhase Phase, string Title, int Lane);
