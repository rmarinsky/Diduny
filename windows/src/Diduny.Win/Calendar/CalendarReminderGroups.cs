using Diduny.Win.Core.Calendar;
using Diduny.Win.Core.Calendar.Reminders;
using Diduny.Win.Main.Controls;
using Diduny.Win.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using static Diduny.Win.Main.Pages.SettingsLayout;

namespace Diduny.Win.Calendar;

// Port of: CalendarSettingsSection reminder, joining and menu bar groups (Diduny/Features/Calendar/CalendarSettingsSection.swift)
// and VocabularySettingsView "Meetings" group (Diduny/Features/Settings/VocabularySettingsView.swift:157-166).
/// <summary>The Reminders, Joining and Tray groups of the Meetings page (spec 12 section 3.3), only when connected.</summary>
internal static class CalendarReminderGroups
{
    private static readonly int[] LeadMinutes = [0, 1, 5, 15, 60];
    private static readonly int[] DisplayMinutes = [15, 60, 1440];

    public static void Add(StackPanel column, CalendarSettingsSource source, Localizer s, Func<bool> loading, Action openModes)
    {
        if (!source.IsConnected())
        {
            return;
        }

        var reminders = source.Reminders;
        var prefs = reminders.Preferences;
        void Update(Func<CalendarReminderPreferences, CalendarReminderPreferences> change)
        {
            if (!loading())
            {
                reminders.Update(change);
            }
        }

        // Reminders.
        column.Children.Add(Spaced(GroupHeading(s["Reminder_GroupReminders"])));
        column.Children.Add(PickerRow(
            s["Reminder_BeforeMeeting"],
            s["Reminder_BeforeMeetingCaption"],
            "meetings.calendar.reminderMinutes",
            [.. LeadMinutes.Select(m => (LeadText(s, m), m == prefs.ReminderMinutes, (Action)(() => Update(p => p with { ReminderMinutes = m }))))]));
        column.Children.Add(PickerRow(
            s["Reminder_WhenStarts"],
            null,
            "meetings.calendar.reminderStyle",
            [.. new[] { (CalendarReminderStyle.FullScreen, "Reminder_StyleFullScreen"), (CalendarReminderStyle.Window, "Reminder_StyleWindow"), (CalendarReminderStyle.Off, "Reminder_Off") }
                .Select(x => (s[x.Item2], x.Item1 == prefs.Style, (Action)(() => Update(p => p with { Style = x.Item1 }))))]));
        var repeat = SwitchRow(column, s["Reminder_RepeatRow"], s["Reminder_RepeatCaption"], "meetings.calendar.repeat", prefs.RepeatDuringMeeting, on => Update(p => p with { RepeatDuringMeeting = on }), loading, hairline: false);
        repeat.IsEnabled = prefs.Style != CalendarReminderStyle.Off;

        // Joining.
        column.Children.Add(Spaced(GroupHeading(s["Reminder_GroupJoining"])));
        var browsers = source.Browsers;
        var browserName = prefs.BrowserKey is { } key ? browsers.FirstOrDefault(b => b.Key == key)?.Name ?? s["Reminder_DefaultBrowser"] : s["Reminder_DefaultBrowser"];
        List<(string, bool, Action)> browserItems = [(s["Reminder_DefaultBrowser"], prefs.BrowserKey is null, () => Update(p => p with { BrowserKey = null }))];
        browserItems.AddRange(browsers.Select(b => (b.Name, b.Key == prefs.BrowserKey, (Action)(() => Update(p => p with { BrowserKey = b.Key })))));
        column.Children.Add(PickerRow(s["Reminder_OpenLinksIn"], null, "meetings.calendar.browser", browserItems, browserName));
        SwitchRow(column, s["Reminder_OpenInApps"], null, "meetings.calendar.openInApps", prefs.OpenInApps, on => Update(p => p with { OpenInApps = on }), loading);
        SwitchRow(column, s["Reminder_RecordOnJoin"], null, "meetings.calendar.recordOnJoin", prefs.RecordOnJoin, on => Update(p => p with { RecordOnJoin = on }), loading);
        var transcribe = new SettingsRow { Title = s["Reminder_TranscribeRow"], Caption = s["Reminder_TranscribeCaption"], ShowsHairline = false };
        transcribe.Controls.Add(new TextBlock { Text = s[source.TranscribeValueKey()], Style = Style("MetaTextStyle"), FontSize = Res<double>("BodyFontSize"), VerticalAlignment = VerticalAlignment.Center });
        var open = new Button { Content = s["Meetings_OpenModes"], Style = Style("ChipButtonStyle") };
        AutomationProperties.SetAutomationId(open, "meetings.calendar.openModes");
        open.Click += (_, _) => openModes();
        transcribe.Controls.Add(open);
        column.Children.Add(transcribe);

        // Tray (Mac "Menu bar").
        column.Children.Add(Spaced(GroupHeading(s["TrayCal_Group"])));
        column.Children.Add(PickerRow(
            s["TrayCal_ShowNext"],
            null,
            "meetings.calendar.displayMinutes",
            [.. DisplayMinutes.Select(m => (DisplayText(s, m), m == prefs.DisplayMinutes, (Action)(() => Update(p => p with { DisplayMinutes = m }))))]));
        SwitchRow(column, s["TrayCal_ShowTomorrow"], null, "meetings.calendar.showTomorrow", prefs.ShowTomorrow, on => Update(p => p with { ShowTomorrow = on }), loading);
        SwitchRow(column, s["TrayCal_ShowWithoutLink"], null, "meetings.calendar.showWithoutLink", prefs.ShowWithoutLink, on => Update(p => p with { ShowWithoutLink = on }), loading);
        SwitchRow(column, s["TrayCal_HideNames"], s["TrayCal_HideNamesCaption"], "meetings.calendar.hideNames", prefs.HideNames, on => Update(p => p with { HideNames = on }), loading, hairline: false);
    }

    /// <summary>Vocabulary "Meetings" group (spec 12 section 3.5): hidden when no calendar provider is configured.</summary>
    public static void AddVocabulary(StackPanel column, CalendarSettingsSource? source, Core.Settings.SettingsStore settings, Localizer s, Func<TextBlock> heading, Func<string, TextBlock> hint)
    {
        if (source?.ProvidersConfigured() != true)
        {
            return;
        }

        column.Children.Add(heading());
        var row = new SettingsRow { Title = s["Reminder_VocabUseCalendar"], ShowsHairline = false };
        var ready = false;
        var toggle = Switch(s["Reminder_VocabUseCalendar"], on => settings.SpeechUsesCalendarContext = on, () => !ready);
        toggle.IsOn = settings.SpeechUsesCalendarContext;
        ready = true;
        AutomationProperties.SetAutomationId(toggle, "vocabulary.calendarContext");
        row.Controls.Add(toggle);
        column.Children.Add(row);
        column.Children.Add(hint(s["Reminder_VocabUseCalendarHint"]));
    }

    private static string LeadText(Localizer s, int minutes) => minutes switch
    {
        0 => s["Reminder_Off"],
        1 => s["Reminder_Lead1"],
        5 => s["Reminder_Lead5"],
        15 => s["Reminder_Lead15"],
        _ => s["Reminder_Lead60"],
    };

    private static string DisplayText(Localizer s, int minutes) => minutes switch
    {
        15 => s["Reminder_Lead15"],
        60 => s["Reminder_Lead60"],
        _ => s["TrayCal_AllDay"],
    };

    private static FrameworkElement Spaced(FrameworkElement heading)
    {
        heading.Margin = new Thickness(0, 18, 0, 8);
        return heading;
    }

    private static SettingsRow PickerRow(string title, string? caption, string automationId, List<(string Text, bool Chosen, Action Pick)> items, string? value = null)
    {
        var row = new SettingsRow { Title = title, Caption = caption };
        var menu = new Microsoft.UI.Xaml.Controls.MenuFlyout();
        foreach (var (text, chosen, pick) in items)
        {
            menu.Items.Add(MenuItem(text, chosen, pick));
        }

        var field = PickerField(null, value ?? items.FirstOrDefault(i => i.Chosen).Text ?? items[0].Text, menu, title);
        field.MinWidth = 200;
        AutomationProperties.SetAutomationId(field, automationId);
        row.Controls.Add(field);
        return row;
    }

    private static ToggleSwitch SwitchRow(StackPanel column, string title, string? caption, string automationId, bool on, Action<bool> changed, Func<bool> loading, bool hairline = true)
    {
        var row = new SettingsRow { Title = title, Caption = caption, ShowsHairline = hairline };
        var toggle = Switch(title, changed, loading);
        toggle.IsOn = on;
        AutomationProperties.SetAutomationId(toggle, automationId);
        row.Controls.Add(toggle);
        column.Children.Add(row);
        return toggle;
    }
}
