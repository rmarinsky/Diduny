using Diduny.Win.Core.Meetings.Translation;
using Diduny.Win.Core.Presentation;
using Diduny.Win.Core.Shortcuts;
using Diduny.Win.Main.Controls;
using Diduny.Win.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using static Diduny.Win.Main.Pages.SettingsLayout;

namespace Diduny.Win.Main.Pages;

// Port of: the Translate meeting row of ModesSettingsView (ModeRow .meetingTranslation: Engine, "Between", the
// shortcut) and its ModeExpander (Stop after silence) (Diduny/Features/Settings/ModesSettingsView.swift, Modes/*).
// Spec 11 section 4.6.
// OPEN-QUESTION: the engine menus of this page still hold Diduny Cloud alone (as the other rows); the Whisper, Parakeet
// and ElevenLabs rows come with the engine menus of the Modes page.
public sealed partial class ModesPage
{
    private void AddTranslateMeetingRow()
    {
        AddModeRow(
            ShortcutAction.MeetingTranslation,
            "",
            s[MeetingTranslationKeys.ModesRow],
            s[MeetingTranslationKeys.ModesCaptionLive],
            BetweenField(),
            TranslateMeetingOptions);
    }

    /// <summary>"Between": the pair a Translate meeting starts with, from Your languages (the default pair).</summary>
    private Button BetweenField()
    {
        var current = Settings.TranslationPair ?? Settings.DefaultTranslationLanguagePair;
        var menu = new MenuFlyout();
        foreach (var pair in Settings.OfferedTranslationPairs)
        {
            var title = $"{ShortcutText.Language(s, pair.LanguageA)} ↔ {ShortcutText.Language(s, pair.LanguageB)}";
            menu.Items.Add(MenuItem(title, pair.HasSameLanguages(current), () => Settings.SelectTranslationPair(pair)));
        }

        var field = PickerField(s[MeetingTranslationKeys.Between], current.ShortLabel, menu.Items.Count > 0 ? menu : null, s[MeetingTranslationKeys.Between]);
        AutomationProperties.SetAutomationId(field, "modes.meetingTranslation.between");
        return field;
    }

    /// <summary>The options of the Translate meeting row: Stop after silence (its own value, the meeting value until set).</summary>
    private StackPanel TranslateMeetingOptions()
    {
        var panel = new StackPanel { Margin = new Thickness(DetailIndent, 0, 0, 10) };
        var title = s["Meetings_StopAfterSilence"];
        var row = new SettingsRow { Title = title, ShowsHairline = false };
        var toggle = Switch(title, on => Settings.MeetingTranslationSilenceAutoStopEnabled = on, () => loading);
        toggle.IsOn = Settings.MeetingTranslationSilenceAutoStopEnabled;
        AutomationProperties.SetAutomationId(toggle, "modes.meetingTranslation.silence");
        var stored = Settings.MeetingTranslationSilenceAutoStopSeconds;
        var options = MeetingPresentation.SilenceOptions(stored);
        var seconds = new ComboBox { IsEnabled = toggle.IsOn, VerticalAlignment = VerticalAlignment.Center, MinWidth = 90 };
        foreach (var option in options)
        {
            seconds.Items.Add(s.Format("Meetings_Seconds", (int)option));
        }

        seconds.SelectedIndex = options.ToList().IndexOf(stored);
        AutomationProperties.SetName(seconds, title);
        AutomationProperties.SetAutomationId(seconds, "modes.meetingTranslation.silenceSeconds");
        seconds.SelectionChanged += (_, _) =>
        {
            if (!loading && seconds.SelectedIndex >= 0)
            {
                Settings.MeetingTranslationSilenceAutoStopSeconds = options[seconds.SelectedIndex];
            }
        };
        row.Controls.Add(toggle);
        row.Controls.Add(seconds);
        panel.Children.Add(row);
        return panel;
    }
}
