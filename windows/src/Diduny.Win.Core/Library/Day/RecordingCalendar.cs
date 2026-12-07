using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text.Json;
using Diduny.Win.Core.Calendar;

namespace Diduny.Win.Core.Library.Day;

/// <summary>
/// The calendar fields of a <see cref="Recording"/> as contract types (spec 12 section 12.1), for the day view and
/// search. Stream A types <c>Recording.CalendarMeeting</c> (section 6.1); until then it is raw JSON. The two
/// <see cref="From(JsonElement?)"/> overloads let the same call compile before and after that change.
/// </summary>
// P7 C: after stream A merges, the JsonElement overloads are unused and can go.
public static class RecordingCalendar
{
    private static readonly ConditionalWeakTable<Recording, MeetingBox> Cache = [];

    /// <summary>The linked meeting (Mac <c>recording.calendarMeeting</c>), or null.</summary>
    public static CalendarMeeting? Meeting(Recording recording) =>
        Cache.GetValue(recording, r => new MeetingBox(From(r.CalendarMeeting))).Meeting;

    public static CalendarMeeting? From(CalendarMeeting? meeting) => meeting;

    public static CalendarMeeting? From(JsonElement? element)
    {
        if (element is not { ValueKind: JsonValueKind.Object } value)
        {
            return null;
        }

        try
        {
            return value.Deserialize<CalendarMeeting>(LibraryJson.Options);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>A meeting in the stored JSON shape (attach through the day view, until stream B's link call).</summary>
    public static JsonElement ToJson(CalendarMeeting meeting) => JsonSerializer.SerializeToElement(meeting, LibraryJson.Options);

    /// <summary>
    /// Port of: CalendarMeeting.reminderKey (Diduny/Core/Calendar/CalendarMeeting.swift): <c>id|startEpoch</c>, the
    /// epoch as Swift prints a Double ("1762675200.0").
    /// </summary>
    public static string ReminderKey(CalendarMeeting meeting) => meeting.Id + "|" + SwiftDouble(meeting.Start.ToUnixTimeMilliseconds() / 1000.0);

    private static string SwiftDouble(double value)
    {
        var text = value.ToString("R", CultureInfo.InvariantCulture);
        return text.Contains('.', StringComparison.Ordinal) || text.Contains('E', StringComparison.Ordinal) ? text : text + ".0";
    }

    private sealed class MeetingBox(CalendarMeeting? meeting)
    {
        public CalendarMeeting? Meeting { get; } = meeting;
    }
}
