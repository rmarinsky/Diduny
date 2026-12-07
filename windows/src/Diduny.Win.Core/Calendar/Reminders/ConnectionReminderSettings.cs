namespace Diduny.Win.Core.Calendar.Reminders;

// Port of: the reminder, joining and menu fields of CalendarConfiguration and CalendarConnection.updatePreferences
// (Diduny/Core/Calendar/CalendarConnection.swift).
/// <summary>
/// <see cref="ICalendarReminderSettings"/> over the <c>calendar.connection.v1</c> blob of <see cref="CalendarConnection"/>
/// (spec 12 section 3.3): every change is written at once, the ledger is the blob's <c>ledger</c>.
/// </summary>
public sealed class ConnectionReminderSettings : ICalendarReminderSettings
{
    private readonly CalendarConnection connection;

    public ConnectionReminderSettings(CalendarConnection connection)
    {
        ArgumentNullException.ThrowIfNull(connection);
        this.connection = connection;
        connection.Changed += () => Changed?.Invoke();
    }

    public event Action? Changed;

    public CalendarReminderPreferences Preferences => From(connection.Configuration);

    public CalendarReminderLedger Ledger => connection.Configuration.Ledger;

    public void Update(Func<CalendarReminderPreferences, CalendarReminderPreferences> change)
    {
        ArgumentNullException.ThrowIfNull(change);
        var next = change(Preferences).Clamped();
        connection.UpdatePreferences(c => Apply(next, c));
    }

    public void SaveLedger() => connection.PersistLedger();

    public static CalendarReminderPreferences From(CalendarConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        return new CalendarReminderPreferences
        {
            ReminderMinutes = configuration.ReminderMinutes,
            Style = configuration.ReminderStyle,
            RepeatDuringMeeting = configuration.RepeatDuringMeeting,
            RecordOnJoin = configuration.RecordOnJoin,
            OpenInApps = configuration.OpenInApps,
            BrowserKey = configuration.BrowserBundleId,
            HideNames = configuration.HideNames,
            ShowTomorrow = configuration.ShowTomorrow,
            ShowWithoutLink = configuration.ShowWithoutLink,
            DisplayMinutes = configuration.DisplayMinutes,
        };
    }

    public static void Apply(CalendarReminderPreferences preferences, CalendarConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(preferences);
        ArgumentNullException.ThrowIfNull(configuration);
        configuration.ReminderMinutes = preferences.ReminderMinutes;
        configuration.ReminderStyle = preferences.Style;
        configuration.RepeatDuringMeeting = preferences.RepeatDuringMeeting;
        configuration.RecordOnJoin = preferences.RecordOnJoin;
        configuration.OpenInApps = preferences.OpenInApps;
        configuration.BrowserBundleId = preferences.BrowserKey;
        configuration.HideNames = preferences.HideNames;
        configuration.ShowTomorrow = preferences.ShowTomorrow;
        configuration.ShowWithoutLink = preferences.ShowWithoutLink;
        configuration.DisplayMinutes = preferences.DisplayMinutes;
    }
}
