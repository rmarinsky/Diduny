namespace Diduny.Win.Core.Calendar.Reminders;

// Port of: CalendarConfiguration.ReminderStyle (Diduny/Core/Calendar/CalendarConnection.swift)
public enum CalendarReminderStyle
{
    FullScreen,
    Window,
    Off,
}

// Port of: the reminder, joining and menu fields of CalendarConfiguration (Diduny/Core/Calendar/CalendarConnection.swift).
/// <summary>
/// The Reminders, Joining and Tray groups of Meetings › Calendar (spec 12 section 3.3). Stream A owns the
/// <c>calendar.connection.v1</c> blob; it implements <see cref="ICalendarReminderSettings"/> over these fields.
/// </summary>
public sealed record CalendarReminderPreferences
{
    /// <summary>Minutes before the start for the heads-up; 0 turns it off. Snaps to 0 / 1 / 5 / 15 / 60.</summary>
    public int ReminderMinutes { get; init; } = 5;

    public CalendarReminderStyle Style { get; init; } = CalendarReminderStyle.FullScreen;

    public bool RepeatDuringMeeting { get; init; } = true;

    public bool RecordOnJoin { get; init; } = true;

    public bool OpenInApps { get; init; }

    /// <summary>The StartMenuInternet key of the chosen browser (Mac <c>browserBundleID</c>); null = default browser.</summary>
    public string? BrowserKey { get; init; }

    public bool HideNames { get; init; }

    public bool ShowTomorrow { get; init; } = true;

    public bool ShowWithoutLink { get; init; } = true;

    /// <summary>"Show the next meeting in the tray": 15, 60 or 1440 minutes before.</summary>
    public int DisplayMinutes { get; init; } = 60;

    /// <summary>Port of: CalendarConnection.updatePreferences clamps.</summary>
    public CalendarReminderPreferences Clamped() => this with
    {
        DisplayMinutes = Math.Clamp(DisplayMinutes, 0, 1440),
        ReminderMinutes = Math.Clamp(ReminderMinutes, 0, 60),
    };
}

/// <summary>The reminder preferences and the reminder history (port). Writes persist at once.</summary>
public interface ICalendarReminderSettings
{
    CalendarReminderPreferences Preferences { get; }

    CalendarReminderLedger Ledger { get; }

    event Action? Changed;

    void Update(Func<CalendarReminderPreferences, CalendarReminderPreferences> change);

    /// <summary>The ledger changed (Mac <c>persist()</c> after deliver, acknowledge and snooze).</summary>
    void SaveLedger();
}

/// <summary>Tests, and the app until stream A's connection stores the blob.</summary>
public sealed class InMemoryCalendarReminderSettings : ICalendarReminderSettings
{
    public CalendarReminderPreferences Preferences { get; private set; } = new();

    public CalendarReminderLedger Ledger { get; } = new();

    public int LedgerSaves { get; private set; }

    public event Action? Changed;

    public void Update(Func<CalendarReminderPreferences, CalendarReminderPreferences> change)
    {
        ArgumentNullException.ThrowIfNull(change);
        Preferences = change(Preferences).Clamped();
        Changed?.Invoke();
    }

    public void SaveLedger() => LedgerSaves++;
}
