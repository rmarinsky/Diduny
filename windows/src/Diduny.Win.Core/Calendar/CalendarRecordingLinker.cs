using Diduny.Win.Core.Library;
using Diduny.Win.Core.Logging;

namespace Diduny.Win.Core.Calendar;

/// <summary>
/// Port of: CalendarRecordingLinker (Diduny/App/AppDelegate+Calendar.swift). Links finished meeting recordings to the
/// calendar event they overlap (spec 12 section 3.2). Runs only when the calendar is connected, event details are on and
/// at least one calendar is selected. A recording that matched nothing is not read again until the selection or the
/// calendar changes. Logs carry counts only.
/// </summary>
public sealed class CalendarRecordingLinker(
    ICalendarConnection connection,
    Func<CalendarLinkerState> state,
    Func<IReadOnlyList<Recording>> recordings,
    Func<IReadOnlyDictionary<Guid, CalendarRecordingMatch>, Task<bool>> apply)
{
    /// <summary>Recordings less than a day apart share one calendar read.</summary>
    public static readonly TimeSpan WindowGap = TimeSpan.FromDays(1);

    /// <summary>Each read reaches one hour before and after the recordings.</summary>
    public static readonly TimeSpan ReadMargin = TimeSpan.FromHours(1);

    private readonly HashSet<Guid> attempted = [];
    private string selection = string.Empty;
    private bool running;

    public CalendarRecordingLinker(ICalendarConnection connection, Func<CalendarLinkerState> state, RecordingsLibrary library)
        : this(connection, state, () => library.Items, library.ApplyCalendarMatchesAsync)
    {
    }

    /// <summary>Call on the UI thread (one run at a time).</summary>
    public async Task RunAsync(CancellationToken cancellationToken = default)
    {
        var current = state();
        if (running || !current.Connected || !current.EventDetails || current.Selected.Count == 0)
        {
            return;
        }

        var key = string.Join(",", current.Selected.Order(StringComparer.Ordinal));
        if (key != selection)
        {
            attempted.Clear();
            selection = key;
        }

        var pending = Pending(recordings()).Where(r => !attempted.Contains(r.Id)).ToList();
        if (pending.Count == 0)
        {
            return;
        }

        running = true;
        try
        {
            var events = new List<CalendarMeeting>();
            foreach (var (start, end) in Windows(pending))
            {
                try
                {
                    events.AddRange(await connection.ReadMeetingsAsync(start - ReadMargin, end + ReadMargin, cancellationToken));
                }
                catch (CalendarReadException ex)
                {
                    Log.App.Info($"calendar linker read failed error={Log.Public(ex.Error.ToString())}");
                    return;
                }
            }

            var matches = pending.ToDictionary(r => r.Id, r => CalendarMeetingRules.Match(r.Start, r.End, events));
            if (await apply(matches))
            {
                attempted.UnionWith(pending.Select(r => r.Id));
                Log.App.Info($"calendar linker checked={pending.Count} linked={matches.Values.Count(m => m.Meeting is not null)} ambiguous={matches.Values.Count(m => m.Candidates.Count > 0)}");
            }
        }
        finally
        {
            running = false;
        }
    }

    /// <summary>Events were added or moved: recordings that matched nothing may match now.</summary>
    public void CalendarChanged() => attempted.Clear();

    /// <summary>Unlinked, finished meeting recordings that are not waiting for the person to choose an event.</summary>
    internal static IReadOnlyList<(Guid Id, DateTimeOffset Start, DateTimeOffset End)> Pending(IEnumerable<Recording> recordings)
    {
        var result = new List<(Guid, DateTimeOffset, DateTimeOffset)>();
        foreach (var recording in recordings)
        {
            if (!recording.Type.IsMeetingLike() || recording.CalendarMeeting is not null || recording.CalendarLinkDeclined == true
                || recording.CalendarCandidates is { Count: > 0 } || recording.Status.IsInProgressCapture()
                || recording.ResolvedEndedAt is not { } end || end <= recording.CreatedAt)
            {
                continue;
            }

            result.Add((recording.Id, recording.CreatedAt, end));
        }

        return result;
    }

    /// <summary>Recordings less than a day apart share one calendar read.</summary>
    internal static IReadOnlyList<(DateTimeOffset Start, DateTimeOffset End)> Windows(IEnumerable<(Guid Id, DateTimeOffset Start, DateTimeOffset End)> recordings)
    {
        var windows = new List<(DateTimeOffset Start, DateTimeOffset End)>();
        foreach (var recording in recordings.OrderBy(r => r.Start))
        {
            if (windows.Count > 0 && recording.Start - windows[^1].End < WindowGap)
            {
                var last = windows[^1];
                windows[^1] = (last.Start, last.End > recording.End ? last.End : recording.End);
            }
            else
            {
                windows.Add((recording.Start, recording.End));
            }
        }

        return windows;
    }
}
