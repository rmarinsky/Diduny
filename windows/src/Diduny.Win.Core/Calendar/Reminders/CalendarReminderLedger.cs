using System.Text.Json.Serialization;

namespace Diduny.Win.Core.Calendar.Reminders;

// Port of: CalendarReminderLedger (Diduny/Core/Calendar/CalendarMeeting.swift)
/// <summary>
/// Which meeting occurrences were reminded, joined, dismissed or snoozed. History keeps 24 h. <c>shown</c> is per app
/// session (not saved), so a running meeting is offered again after relaunch, wake or unlock. The JSON keys are the Mac
/// Codable keys; it is the <c>ledger</c> field of <c>calendar.connection.v1</c> (spec 12 section 2.1).
/// </summary>
public sealed class CalendarReminderLedger
{
    private readonly HashSet<string> shown = new(StringComparer.Ordinal);

    [JsonPropertyName("delivered")]
    public Dictionary<string, DateTimeOffset> Delivered { get; init; } = new(StringComparer.Ordinal);

    [JsonPropertyName("acknowledged")]
    public Dictionary<string, DateTimeOffset> Acknowledged { get; init; } = new(StringComparer.Ordinal);

    [JsonPropertyName("snoozed")]
    public Dictionary<string, DateTimeOffset> Snoozed { get; init; } = new(StringComparer.Ordinal);

    [JsonPropertyName("earlyDelivered")]
    public Dictionary<string, DateTimeOffset> EarlyDelivered { get; init; } = new(StringComparer.Ordinal);

    public void Acknowledge(CalendarMeeting meeting, DateTimeOffset now) => Acknowledged[meeting.AcknowledgementKey()] = now;

    public void Snooze(CalendarMeeting meeting, DateTimeOffset until)
    {
        var key = meeting.AcknowledgementKey();
        Snoozed[key] = until;
        shown.Remove(key);
    }

    public void ResetSession() => shown.Clear();

    /// <summary>
    /// The heads-up before a meeting: once per occurrence, from <paramref name="leadMinutes"/> before the start until a
    /// minute before it. Dismissing it does not acknowledge the meeting, so the start reminder still comes.
    /// </summary>
    public IReadOnlyList<CalendarMeeting> DueEarly(IEnumerable<CalendarMeeting> meetings, IReadOnlySet<string> selected, DateTimeOffset now, DateTimeOffset? fetchedAt, int leadMinutes)
    {
        ArgumentNullException.ThrowIfNull(meetings);
        ArgumentNullException.ThrowIfNull(selected);
        Prune(EarlyDelivered, now.AddSeconds(-86400));
        if (leadMinutes <= 0 || fetchedAt is not { } fetched || !Fresh(now, fetched))
        {
            return [];
        }

        var result = new List<CalendarMeeting>();
        foreach (var meeting in meetings.Where(m => selected.Contains(m.CalendarId) && m.CanRemind()).OrderBy(m => m.Start))
        {
            var untilStart = (meeting.Start - now).TotalSeconds;
            if (untilStart < 60 || untilStart > leadMinutes * 60
                || Acknowledged.ContainsKey(meeting.AcknowledgementKey()) || EarlyDelivered.ContainsKey(meeting.ReminderKey()))
            {
                continue;
            }

            EarlyDelivered[meeting.ReminderKey()] = now;
            result.Add(meeting);
        }

        return result;
    }

    /// <summary>
    /// The start reminder: from five minutes before the start, once per occurrence; with
    /// <paramref name="repeatDuringMeeting"/>, a running meeting with a link or attendees again once per session.
    /// </summary>
    public IReadOnlyList<CalendarMeeting> Due(IEnumerable<CalendarMeeting> meetings, IReadOnlySet<string> selected, DateTimeOffset now, DateTimeOffset? fetchedAt, int leadMinutes, bool repeatDuringMeeting = false)
    {
        ArgumentNullException.ThrowIfNull(meetings);
        ArgumentNullException.ThrowIfNull(selected);
        var dayAgo = now.AddSeconds(-86400);
        Prune(Delivered, dayAgo);
        Prune(Acknowledged, dayAgo);
        Prune(Snoozed, dayAgo);
        if (fetchedAt is not { } fetched || !Fresh(now, fetched))
        {
            return [];
        }

        var lead = now.AddMinutes(Math.Max(0, leadMinutes));
        var result = new List<CalendarMeeting>();
        foreach (var meeting in meetings.Where(m => selected.Contains(m.CalendarId) && m.CanRemind() && m.End > now).OrderBy(m => m.Start))
        {
            var key = meeting.AcknowledgementKey();
            if (Acknowledged.ContainsKey(key) || shown.Contains(key))
            {
                continue;
            }

            if (Snoozed.TryGetValue(key, out var until))
            {
                if (until > now)
                {
                    continue;
                }

                Snoozed.Remove(key);
            }
            else
            {
                var upcoming = meeting.Start >= now.AddSeconds(-300) && meeting.Start <= lead && !Delivered.ContainsKey(meeting.ReminderKey());
                // Only real meetings come back while running, not focus or travel blocks.
                var running = repeatDuringMeeting && meeting.Start <= now
                    && (meeting.MeetingUrl is not null || (meeting.Attendees?.Count ?? 0) > 0);
                if (!upcoming && !running)
                {
                    continue;
                }
            }

            Delivered[meeting.ReminderKey()] = now;
            shown.Add(key);
            result.Add(meeting);
        }

        return result;
    }

    private static bool Fresh(DateTimeOffset now, DateTimeOffset fetchedAt)
    {
        var age = (now - fetchedAt).TotalSeconds;
        return age is >= 0 and <= 300;
    }

    private static void Prune(Dictionary<string, DateTimeOffset> entries, DateTimeOffset after)
    {
        foreach (var key in entries.Where(e => e.Value <= after).Select(e => e.Key).ToList())
        {
            entries.Remove(key);
        }
    }
}
