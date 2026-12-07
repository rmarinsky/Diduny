namespace Diduny.Win.Core.Calendar.Reminders;

// Port of: CalendarTimeline (Diduny/Core/Calendar/CalendarMeeting.swift)
/// <summary>
/// Positions are fractions of an eight-hour window starting two hours before the current hour. Overlapping meetings go
/// to separate lanes; each meeting takes the first lane free at its start.
/// </summary>
public sealed class CalendarTimeline
{
    public CalendarTimeline(IEnumerable<CalendarMeeting> meetings, DateTimeOffset now, TimeZoneInfo? zone = null)
    {
        ArgumentNullException.ThrowIfNull(meetings);
        zone ??= TimeZoneInfo.Local;
        var local = TimeZoneInfo.ConvertTime(now, zone);
        var hourStart = new DateTimeOffset(local.Year, local.Month, local.Day, local.Hour, 0, 0, local.Offset);
        var start = hourStart.AddHours(-2);
        var span = TimeSpan.FromHours(8);
        double Position(DateTimeOffset date) => Math.Min(1, Math.Max(0, (date - start).TotalSeconds / span.TotalSeconds));

        Hours = [.. Enumerable.Range(0, 9).Select(i => new TimelineHour(TimeZoneInfo.ConvertTime(start.AddHours(i), zone).Hour, i / 8.0))];
        Now = Position(now);
        var laneEnds = new List<DateTimeOffset>();
        Segments = [.. meetings.Where(m => m.CanRemind() && m.End > start && m.Start < start + span)
            .OrderBy(m => m.Start)
            .Select(m =>
            {
                var lane = laneEnds.FindIndex(end => end <= m.Start);
                if (lane < 0)
                {
                    lane = laneEnds.Count;
                    laneEnds.Add(m.End);
                }
                else
                {
                    laneEnds[lane] = m.End;
                }

                return new TimelineSegment(m.Id, Position(m.Start), Position(m.End), m.Phase(now), m.Title, lane);
            })];
    }

    public IReadOnlyList<TimelineHour> Hours { get; }

    public double Now { get; }

    public IReadOnlyList<TimelineSegment> Segments { get; }

    public int Lanes => (Segments.Count == 0 ? 0 : Segments.Max(s => s.Lane)) + 1;
}

public readonly record struct TimelineHour(int Hour, double Position);

public sealed record TimelineSegment(string Id, double From, double To, MeetingPhase Phase, string Title, int Lane);

// Port of: CalendarJoinDecision (Diduny/Core/Calendar/CalendarMeeting.swift)
public enum CalendarJoinKind
{
    JoinOnly,
    RecordingUnavailable,
    OpenFailed,
    StartRecording,
    LinkExisting,
    SignInRequired,
}

/// <summary>
/// Port of: CalendarJoinDecision. <see cref="ShowLibrary"/> (start and link) and <see cref="ShowAccount"/> (sign-in) are
/// true for a meeting without a link: nothing opened, so the app shows Recordings or Account.
/// </summary>
public sealed record CalendarJoinDecision(CalendarJoinKind Kind, bool ShowLibrary = false, bool ShowAccount = false)
{
    public static CalendarJoinDecision Resolve(bool record, bool openingSucceeded, bool alreadyRecording, bool busy, bool isSignedIn = true, bool hasMeetingUrl = true)
    {
        if (!openingSucceeded)
        {
            return new(CalendarJoinKind.OpenFailed);
        }

        if (!record)
        {
            return new(CalendarJoinKind.JoinOnly);
        }

        if (!isSignedIn)
        {
            return new(CalendarJoinKind.SignInRequired, ShowAccount: !hasMeetingUrl);
        }

        if (alreadyRecording)
        {
            return new(CalendarJoinKind.LinkExisting, ShowLibrary: !hasMeetingUrl);
        }

        return busy ? new(CalendarJoinKind.RecordingUnavailable) : new(CalendarJoinKind.StartRecording, ShowLibrary: !hasMeetingUrl);
    }
}
