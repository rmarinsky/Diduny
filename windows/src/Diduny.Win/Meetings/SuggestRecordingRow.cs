using Diduny.Win.Main;
using Diduny.Win.Main.Controls;
using Diduny.Win.Main.Pages;
using Microsoft.UI.Xaml.Automation;

namespace Diduny.Win.Meetings;

// Port of: ModeExpanders, meeting, the "Suggest recording when a meeting starts" toggle bound to
// meetingSuggestionsEnabled (Diduny/Features/Settings/Modes/ModeExpanders.swift). P6 S3, spec 11 section 7.
/// <summary>The Modes → Meeting row that turns the call prompt on or off. Written at once, like every settings row.</summary>
internal static class SuggestRecordingRow
{
    public static SettingsRow Create(MainWindowServices services, Func<bool> loading)
    {
        var s = services.Strings;
        var settings = services.Settings;
        var row = new SettingsRow { Title = s["Prompt_SuggestRecording"] };
        var toggle = SettingsLayout.Switch(s["Prompt_SuggestRecording"], on => settings.MeetingSuggestionsEnabled = on, loading);
        toggle.IsOn = settings.MeetingSuggestionsEnabled;
        AutomationProperties.SetAutomationId(toggle, "modes.meeting.suggest");
        row.Controls.Add(toggle);
        return row;
    }
}
