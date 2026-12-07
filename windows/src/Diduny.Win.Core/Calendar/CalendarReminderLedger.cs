using System.Globalization;
using System.Text.Json.Nodes;

namespace Diduny.Win.Core.Calendar;

// Port of: CalendarReminderLedger (Diduny/Core/Calendar/CalendarMeeting.swift)
/// <summary>
/// Which meeting occurrences were reminded, joined, dismissed or snoozed. <c>shown</c> is per app session, so a running
/// meeting is offered again after relaunch, wake or unlock. Dates are written as ISO 8601 UTC.
/// </summary>
public sealed class CalendarReminderLedger
{
    private Dictionary<string, DateTimeOffset> delivered = new(StringComparer.Ordinal);
    private Dictionary<string, DateTimeOffset> acknowledged = new(StringComparer.Ordinal);
    private Dictionary<string, DateTimeOffset> snoozed = new(StringComparer.Ordinal);
    private Dictionary<string, DateTimeOffset> earlyDelivered = new(StringComparer.Ordinal);
    private readonly HashSet<string> shown = new(StringComparer.Ordinal);

    public void Acknowledge(CalendarMeeting meeting, DateTimeOffset now) => acknowledged[meeting.AcknowledgementKey()] = now;

    public void Snooze(CalendarMeeting meeting, DateTimeOffset until)
    {
        var key = meeting.AcknowledgementKey();
        snoozed[key] = until;
        shown.Remove(key);
    }

    public void ResetSession() => shown.Clear();

    /// <summary>
    /// The heads-up before a meeting: once per occurrence, from <paramref name="leadMinutes"/> before the start until a
    /// minute before it. Dismissing it does not acknowledge the meeting, so the start reminder still comes.
    /// </summary>
    public IReadOnlyList<CalendarMeeting> DueEarly(IEnumerable<CalendarMeeting> meetings, IReadOnlySet<string> selected, DateTimeOffset now, DateTimeOffset? fetchedAt, int leadMinutes)
    {
        earlyDelivered = Keep(earlyDelivered, now.AddSeconds(-86400));
        if (leadMinutes <= 0 || fetchedAt is not { } fetched || (now - fetched).TotalSeconds is < 0 or > 300)
        {
            return [];
        }

        var result = new List<CalendarMeeting>();
        foreach (var meeting in meetings.Where(m => selected.Contains(m.CalendarId) && m.CanRemind()).OrderBy(m => m.Start))
        {
            var untilStart = (meeting.Start - now).TotalSeconds;
            if (untilStart < 60 || untilStart > leadMinutes * 60
                || acknowledged.ContainsKey(meeting.AcknowledgementKey()) || earlyDelivered.ContainsKey(meeting.ReminderKey()))
            {
                continue;
            }

            earlyDelivered[meeting.ReminderKey()] = now;
            result.Add(meeting);
        }

        return result;
    }

    public IReadOnlyList<CalendarMeeting> Due(IEnumerable<CalendarMeeting> meetings, IReadOnlySet<string> selected, DateTimeOffset now, DateTimeOffset? fetchedAt, int leadMinutes, bool repeatDuringMeeting = false)
    {
        var dayAgo = now.AddSeconds(-86400);
        delivered = Keep(delivered, dayAgo);
        acknowledged = Keep(acknowledged, dayAgo);
        snoozed = Keep(snoozed, dayAgo);
        if (fetchedAt is not { } fetched || (now - fetched).TotalSeconds is < 0 or > 300)
        {
            return [];
        }

        var lead = now.AddSeconds(Math.Max(0, leadMinutes) * 60);
        var result = new List<CalendarMeeting>();
        foreach (var meeting in meetings.Where(m => selected.Contains(m.CalendarId) && m.CanRemind() && m.End > now).OrderBy(m => m.Start))
        {
            var key = meeting.AcknowledgementKey();
            if (acknowledged.ContainsKey(key) || shown.Contains(key))
            {
                continue;
            }

            if (snoozed.TryGetValue(key, out var until))
            {
                if (until > now)
                {
                    continue;
                }

                snoozed.Remove(key);
            }
            else
            {
                var upcoming = meeting.Start >= now.AddSeconds(-300) && meeting.Start <= lead && !delivered.ContainsKey(meeting.ReminderKey());
                // Only real meetings come back while running, not focus or travel blocks.
                var running = repeatDuringMeeting && meeting.Start <= now
                    && (meeting.MeetingUrl is not null || meeting.Attendees is { Count: > 0 });
                if (!upcoming && !running)
                {
                    continue;
                }
            }

            delivered[meeting.ReminderKey()] = now;
            shown.Add(key);
            result.Add(meeting);
        }

        return result;
    }

    /// <summary>The persisted part (Mac coding keys); <c>shown</c> is not written.</summary>
    public JsonObject ToJson() => new()
    {
        ["delivered"] = Write(delivered),
        ["acknowledged"] = Write(acknowledged),
        ["snoozed"] = Write(snoozed),
        ["earlyDelivered"] = Write(earlyDelivered),
    };

    /// <summary>Missing maps read as empty; unreadable dates are dropped.</summary>
    public static CalendarReminderLedger FromJson(JsonNode? node)
    {
        var ledger = new CalendarReminderLedger();
        if (node is not JsonObject obj)
        {
            return ledger;
        }

        ledger.delivered = Read(obj["delivered"]);
        ledger.acknowledged = Read(obj["acknowledged"]);
        ledger.snoozed = Read(obj["snoozed"]);
        ledger.earlyDelivered = Read(obj["earlyDelivered"]);
        return ledger;
    }

    public CalendarReminderLedger Clone() => FromJson(ToJson());

    private static Dictionary<string, DateTimeOffset> Keep(Dictionary<string, DateTimeOffset> map, DateTimeOffset after) =>
        map.Where(p => p.Value > after).ToDictionary(p => p.Key, p => p.Value, StringComparer.Ordinal);

    private static JsonObject Write(Dictionary<string, DateTimeOffset> map)
    {
        var obj = new JsonObject();
        foreach (var (key, value) in map)
        {
            obj[key] = value.UtcDateTime.ToString("o", CultureInfo.InvariantCulture);
        }

        return obj;
    }

    private static Dictionary<string, DateTimeOffset> Read(JsonNode? node)
    {
        var map = new Dictionary<string, DateTimeOffset>(StringComparer.Ordinal);
        if (node is not JsonObject obj)
        {
            return map;
        }

        foreach (var (key, value) in obj)
        {
            if (value is JsonValue v && v.TryGetValue<string>(out var text)
                && DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var date))
            {
                map[key] = date;
            }
        }

        return map;
    }
}
