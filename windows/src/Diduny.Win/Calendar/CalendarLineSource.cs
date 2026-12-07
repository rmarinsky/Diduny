using System.Text.Json;
using Diduny.Win.Core.Calendar;
using Diduny.Win.Core.Calendar.Reminders;
using Diduny.Win.Core.Library;
using Diduny.Win.Core.Logging;

namespace Diduny.Win.Calendar;

/// <summary>The calendar line of one recording (spec 12 section 6.3).</summary>
public abstract record CalendarLineState
{
    public sealed record Linked(CalendarMeeting Meeting) : CalendarLineState;

    /// <summary>Unlinked, and the recording starts inside this event.</summary>
    public sealed record SameTime(CalendarMeeting Meeting) : CalendarLineState;

    public sealed record Candidates(IReadOnlyList<CalendarMeeting> Meetings) : CalendarLineState;

    /// <summary>Connected, nothing found yet: "No calendar event." + "Find one".</summary>
    public sealed record Nothing : CalendarLineState;

    /// <summary>No calendar connected, or a recording that cannot link (imported file): no line.</summary>
    public sealed record Hidden : CalendarLineState;
}

/// <summary>What the detail's calendar line reads and writes.</summary>
public interface ICalendarLineSource
{
    CalendarLineState State(Guid recordingId);

    /// <summary>Events within ±15 min of the recording ("Find one"); null when the calendar could not be read.</summary>
    Task<IReadOnlyList<CalendarMeeting>?> FindAsync(Guid recordingId);

    /// <summary>Links the event, or detaches (null: <c>calendarLinkDeclined</c> = true).</summary>
    Task<bool> LinkAsync(Guid recordingId, CalendarMeeting? meeting);

    void OpenMeetingLink(string url);

    string TimeRange(CalendarMeeting meeting);
}

// Port of: RecordingDetailView calendar section and RecordingsLibraryView+Actions attach / detach
// (Diduny/Features/Recordings/RecordingDetailView.swift:214-327, RecordingsLibraryView+Actions.swift:108-131).
/// <summary>
/// The calendar line over the library and the connection. Typed fields of <c>Recording</c> are stream A's (6.1); until
/// then the stored JSON is read here. Voice notes can attach; imported files cannot.
/// </summary>
internal sealed class LibraryCalendarLineSource(
    RecordingsLibrary library,
    Func<ICalendarConnection?> connection,
    Func<CalendarReminderPreferences> preferences,
    CalendarTextFormatter text) : ICalendarLineSource
{
    public CalendarLineState State(Guid recordingId)
    {
        var row = library.Items.FirstOrDefault(r => r.Id == recordingId);
        if (row is null || row.Type == RecordingType.FileTranscription)
        {
            return new CalendarLineState.Hidden();
        }

        if (RecordingsLibrary.LinkedCalendarMeeting(row) is { } linked)
        {
            return new CalendarLineState.Linked(linked);
        }

        if (connection() is not { IsConnected: true } calendar)
        {
            return new CalendarLineState.Hidden();
        }

        if (Candidates(row) is { Count: > 0 } candidates)
        {
            return new CalendarLineState.Candidates(candidates);
        }

        var same = calendar.CurrentMeetings.FirstOrDefault(m => m.CanRemind() && m.Start <= row.CreatedAt && m.End > row.CreatedAt);
        return same is null ? new CalendarLineState.Nothing() : new CalendarLineState.SameTime(same);
    }

    public async Task<IReadOnlyList<CalendarMeeting>?> FindAsync(Guid recordingId)
    {
        if (library.Items.FirstOrDefault(r => r.Id == recordingId) is not { } row || connection() is not { } calendar)
        {
            return null;
        }

        var end = row.CreatedAt.AddSeconds(Math.Max(0, row.DurationSeconds));
        try
        {
            var meetings = await calendar.ReadMeetingsAsync(row.CreatedAt.AddMinutes(-15), end.AddMinutes(15), CancellationToken.None);
            return [.. meetings.Where(m => m.CanRemind()).OrderBy(m => m.Start)];
        }
        catch (CalendarReadException ex)
        {
            Log.App.Warning($"calendar find failed error={ex.Error}");
            return null;
        }
        catch (HttpRequestException ex)
        {
            Log.App.Warning($"calendar find failed {Log.Error(ex)}");
            return null;
        }
    }

    public Task<bool> LinkAsync(Guid recordingId, CalendarMeeting? meeting) => library.LinkCalendarMeetingAsync(recordingId, meeting);

    public void OpenMeetingLink(string url)
    {
        var prefs = preferences();
        if (ReminderMeetingRules.IsJoinUrl(url))
        {
            _ = Native.Shell.MeetingLinkLauncher.Open(url, prefs.OpenInApps, prefs.BrowserKey);
        }
    }

    public string TimeRange(CalendarMeeting meeting) => $"{text.Time(meeting.Start)} – {text.Time(meeting.End)}";

    private static List<CalendarMeeting>? Candidates(Recording row)
    {
        try
        {
            return row.CalendarCandidates is { ValueKind: JsonValueKind.Array } json
                ? JsonSerializer.Deserialize<List<CalendarMeeting>>(json, LibraryJson.Options)
                : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }
}
