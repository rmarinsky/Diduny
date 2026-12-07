using Diduny.Win.Core.Logging;
using Diduny.Win.Core.Time;

namespace Diduny.Win.Core.Calendar.Reminders;

// Port of: the reminder and join side of CalendarConnection (Diduny/Core/Calendar/CalendarConnection.swift):
// deliverReminders, join, joinFromMenu, acknowledge, snooze, acknowledgeMeetingsInProgress, resetReminderSession,
// setScreenLocked, hasFreshSnapshot.
/// <summary>
/// The two reminders (spec 12 section 4.1) over <see cref="ICalendarConnection"/>. The app calls <see cref="Tick"/> every
/// 15 s and after each read (<see cref="ICalendarConnection.Changed"/>), on the UI thread.
/// </summary>
public sealed class CalendarReminderScheduler
{
    public const double TickSeconds = 15;

    private readonly ICalendarConnection connection;
    private readonly ICalendarReminderSettings settings;
    private readonly IWallClock clock;
    private readonly Func<CancellationToken, Task>? refresh;

    /// <param name="refresh">Reads the calendars again (stream A's connection); null when there is none.</param>
    public CalendarReminderScheduler(ICalendarConnection connection, ICalendarReminderSettings settings, IWallClock clock, Func<CancellationToken, Task>? refresh = null)
    {
        this.connection = connection;
        this.settings = settings;
        this.clock = clock;
        this.refresh = refresh;
    }

    /// <summary>The start reminder is due (Mac <c>onReminder</c>).</summary>
    public event Action<IReadOnlyList<CalendarMeeting>>? ReminderDue;

    /// <summary>The heads-up is due (Mac <c>onEarlyReminder</c>).</summary>
    public event Action<IReadOnlyList<CalendarMeeting>>? EarlyReminderDue;

    /// <summary>Meeting, record, and the reminder's per-meeting pick (null: Settings › Modes decides). Mac <c>onJoin</c>.</summary>
    public event Action<CalendarMeeting, bool, bool?>? JoinRequested;

    public bool IsScreenLocked { get; private set; }

    public ICalendarReminderSettings Settings => settings;

    /// <summary>Port of: hasFreshSnapshot: connected and read within the last 300 s.</summary>
    public bool HasFreshSnapshot =>
        connection.IsConnected && connection.LastRead is { } read && (clock.UtcNow - read).TotalSeconds is >= 0 and <= 300;

    /// <summary>Port of: currentMeetings: fresh, can remind, not ended, by start.</summary>
    public IReadOnlyList<CalendarMeeting> CurrentMeetings
    {
        get
        {
            if (!HasFreshSnapshot)
            {
                return [];
            }

            var now = clock.UtcNow;
            return [.. connection.CurrentMeetings.Where(m => m.CanRemind() && m.End > now).OrderBy(m => m.Start)];
        }
    }

    /// <summary>Port of: agendaMeetings: unlike <see cref="CurrentMeetings"/>, keeps ended meetings (the tray shows the whole day).</summary>
    public IReadOnlyList<CalendarMeeting> AgendaMeetings =>
        connection is CalendarConnection real
            ? real.AgendaMeetings // Its CurrentMeetings drops ended meetings.
            : HasFreshSnapshot ? [.. connection.CurrentMeetings.Where(m => m.CanRemind())] : [];

    /// <summary>Port of: deliverReminders. The start reminder replaces a heads-up that is still on screen.</summary>
    public void Tick()
    {
        if (IsScreenLocked)
        {
            return;
        }

        var now = clock.UtcNow;
        var preferences = settings.Preferences;
        var meetings = HasFreshSnapshot ? connection.CurrentMeetings : [];
        var selected = meetings.Select(m => m.CalendarId).ToHashSet(StringComparer.Ordinal);
        var fetchedAt = HasFreshSnapshot ? connection.LastRead : null;
        var early = EarlyReminderDue is null
            ? []
            : settings.Ledger.DueEarly(meetings, selected, now, fetchedAt, preferences.ReminderMinutes);
        var due = ReminderDue is null || preferences.Style == CalendarReminderStyle.Off
            ? []
            : settings.Ledger.Due(meetings, selected, now, fetchedAt, leadMinutes: 0, preferences.RepeatDuringMeeting);
        if (early.Count == 0 && due.Count == 0)
        {
            return;
        }

        settings.SaveLedger();
        if (due.Count > 0)
        {
            Log.App.Info($"calendar reminder due count={due.Count}");
            ReminderDue?.Invoke(due);
        }
        else
        {
            Log.App.Info($"calendar heads-up due count={early.Count}");
            EarlyReminderDue?.Invoke(early);
        }
    }

    /// <summary>
    /// Port of: join(_:record:local:). The meeting must be in the fresh read with the same start and link, and the link must
    /// be a join link (or there is none and it records). Joining acknowledges it.
    /// </summary>
    public bool Join(CalendarMeeting meeting, bool record, bool? local = null)
    {
        ArgumentNullException.ThrowIfNull(meeting);
        var current = CurrentMeetings.FirstOrDefault(m => m.Id == meeting.Id);
        if (current is null || current.Start != meeting.Start || current.MeetingUrl != meeting.MeetingUrl
            || !(current.MeetingUrl is { } url ? CalendarMeetingRules.IsJoinUrl(url) : record)
            || JoinRequested is null)
        {
            return false;
        }

        Acknowledge([current]);
        JoinRequested(current, record, local);
        return true;
    }

    /// <summary>
    /// Port of: joinFromMenu. A stale read is refreshed first. Returns null when it joined, else the message
    /// (<c>Reminder_RefreshFailed</c> or <c>Reminder_MeetingChanged</c>).
    /// </summary>
    public async Task<string?> JoinFromMenuAsync(CalendarMeeting meeting, bool record, bool? local = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(meeting);
        if (!HasFreshSnapshot && refresh is not null)
        {
            await refresh(cancellationToken).ConfigureAwait(true);
        }

        if (!HasFreshSnapshot)
        {
            return "Reminder_RefreshFailed";
        }

        return Join(meeting, meeting.MeetingUrl is null || record, local) ? null : "Reminder_MeetingChanged";
    }

    /// <summary>Joined or dismissed: the start reminder is not offered again for this occurrence.</summary>
    public void Acknowledge(IReadOnlyCollection<CalendarMeeting> meetings)
    {
        ArgumentNullException.ThrowIfNull(meetings);
        if (meetings.Count == 0)
        {
            return;
        }

        var now = clock.UtcNow;
        foreach (var meeting in meetings)
        {
            settings.Ledger.Acknowledge(meeting, now);
        }

        settings.SaveLedger();
    }

    public void Snooze(IReadOnlyCollection<CalendarMeeting> meetings, int minutes)
    {
        ArgumentNullException.ThrowIfNull(meetings);
        var until = clock.UtcNow.AddMinutes(minutes);
        foreach (var meeting in meetings)
        {
            settings.Ledger.Snooze(meeting, until);
        }

        settings.SaveLedger();
    }

    /// <summary>The call detector saw a call: meetings running now or starting within five minutes count as joined.</summary>
    public void AcknowledgeMeetingsInProgress()
    {
        var now = clock.UtcNow;
        Acknowledge([.. CurrentMeetings.Where(m => m.Start <= now.AddSeconds(300) && m.End > now)]);
    }

    /// <summary>After wake or unlock a meeting that is still running and not joined is offered again.</summary>
    public void ResetReminderSession()
    {
        settings.Ledger.ResetSession();
        Tick();
    }

    /// <summary>Reminders wait while the session is locked; unlocking offers them again.</summary>
    public void SetScreenLocked(bool locked)
    {
        var unlocked = IsScreenLocked && !locked;
        IsScreenLocked = locked;
        if (unlocked)
        {
            ResetReminderSession();
        }
    }
}
