using Diduny.Win.Core.Calendar.Reminders;
using Diduny.Win.Core.Meetings;
using Diduny.Win.Core.Meetings.Detection;
using Diduny.Win.Native.Shell;

namespace Diduny.Win.Calendar;

/// <summary>
/// What the Meetings page (Reminders, Joining and Tray groups) and the Vocabulary "Meetings" group read
/// (spec 12 sections 3.3, 3.5). The host fills it; stream A's connection sets <see cref="IsConnected"/> and
/// <see cref="ProvidersConfigured"/>.
/// </summary>
public sealed class CalendarSettingsSource
{
    private IReadOnlyList<BrowserChoice>? browsers;

    public required ICalendarReminderSettings Reminders { get; init; }

    /// <summary>A calendar account is connected: the Reminders, Joining and Tray groups show.</summary>
    public Func<bool> IsConnected { get; init; } = () => false;

    /// <summary>A calendar provider is configured (spec 12 section 1.3): the Vocabulary "Meetings" group shows.</summary>
    public Func<bool> ProvidersConfigured { get; init; } = () => false;

    /// <summary>Settings › Modes › Meeting "Starts in" (the read-only "Transcribe calendar recordings" value).</summary>
    public required Func<MeetingPromptDefaults> MeetingDefaults { get; init; }

    /// <summary>The connection changed (connected, disconnected): the pages build again.</summary>
    public event Action? Changed;

    /// <summary>The installed browsers, read once per launch (spec 12 section 4.4).</summary>
    public IReadOnlyList<BrowserChoice> Browsers => browsers ??= MeetingLinkLauncher.InstalledBrowsers();

    /// <summary>"Local", "Cloud" or "Record only" for the calendar recordings.</summary>
    public string TranscribeValueKey() => MeetingDefaults().StartsIn switch
    {
        MeetingSegment.ThisPc => "Reminder_TranscribeLocal",
        MeetingSegment.Cloud => "Reminder_TranscribeCloud",
        _ => "Reminder_TranscribeRecordOnly",
    };

    public void NotifyChanged() => Changed?.Invoke();
}
