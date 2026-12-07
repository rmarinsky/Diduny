using Diduny.Win.Core.Calendar;

namespace Diduny.Win.Core.Library.Day;

/// <summary>
/// The calendar fields of a <see cref="Recording"/> for the day view and search (spec 12 section 12.1). Stream A
/// typed <c>Recording.CalendarMeeting</c> (section 6.1), so this only forwards to it and to
/// <see cref="CalendarMeetingRules"/>.
/// </summary>
public static class RecordingCalendar
{
    /// <summary>The linked meeting (Mac <c>recording.calendarMeeting</c>), or null.</summary>
    public static CalendarMeeting? Meeting(Recording recording) => recording.CalendarMeeting;

    /// <summary>Port of: CalendarMeeting.reminderKey (Diduny/Core/Calendar/CalendarMeeting.swift).</summary>
    public static string ReminderKey(CalendarMeeting meeting) => meeting.ReminderKey();
}
