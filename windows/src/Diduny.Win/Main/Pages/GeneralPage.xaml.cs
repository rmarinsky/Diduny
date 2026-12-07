using System.Globalization;
using Diduny.Win.Core.Clipboard;
using Diduny.Win.Core.Dictation;
using Diduny.Win.Core.Library;
using Diduny.Win.Core.Settings;
using Diduny.Win.Services;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;

namespace Diduny.Win.Main.Pages;

/// <summary>
/// General (spec 05 section 5; GeneralSettingsView.swift), the P1 rows, bound to <see cref="SettingsStore"/>:
/// app language, launch at login, microphone input, paste, sound, message style, open the panel, microphone
/// permission, retention, delete expired history. Esc cancel and keep audio live on Modes and shortcuts (P2), as on the Mac.
/// Not here in P1: "Show the recording in" (Windows has only the edge panel in v1), the Mic Test button, Help >
/// Setup guide (onboarding is P4). Clipboard (P5 S4): the clipboard history settings and Clear.
/// </summary>
public sealed partial class GeneralPage : UserControl
{
    private static readonly string[] Languages = ["system", "en", "uk"];

    private readonly MainWindowServices services;
    private readonly DispatcherQueue dispatcher;
    private bool loading;

    public GeneralPage(MainWindowServices services)
    {
        this.services = services;
        dispatcher = DispatcherQueue.GetForCurrentThread();
        InitializeComponent();
        var s = services.Strings;
        AutomationProperties.SetName(this, s["General_Title"]);
        PageTitle.Text = s["General_Title"];
        PageSubtitle.Text = s["General_Subtitle"];

        LanguageRow.Title = s["General_AppLanguage"];
        LanguageRow.Caption = s["General_AppLanguageCaption"];
        LaunchRow.Title = s["General_LaunchAtLogin"];

        MicrophoneHeading.Text = s["General_Microphone"];
        InputRow.Title = s["General_Input"];
        InputRow.Caption = s["General_InputCaption"];

        AfterHeading.Text = s["General_AfterRecording"];
        PasteRow.Title = s["General_Paste"];
        PasteRow.Caption = s["General_PasteCaption"];
        SoundRow.Title = s["General_PlaySound"];
        StyleRow.Title = s["General_MessageStyle"];

        WhileHeading.Text = s["General_WhileRecording"];
        PanelRow.Title = s["General_OpenPanel"];

        PermissionsHeading.Text = s["General_Permissions"];
        MicAccessRow.Title = s["General_MicAccess"];
        MicSettingsButton.Content = s["General_OpenWindowsSettings"];
        MicAllowedText.Text = s["General_MicAllowed"];

        HistoryHeading.Text = s["General_History"];
        KeepDictationRow.Title = s["General_KeepDictation"];
        KeepMeetingsRow.Title = s["General_KeepMeetings"];
        ExpiredRow.Title = s["General_ExpiredHistory"];
        DeleteNowButton.Content = s["General_DeleteNow"];

        ClipboardHeading.Text = s["Clipboard_Heading"];
        ClipboardKeepRow.Title = s["Clipboard_KeepFor"];
        ClipboardRowsRow.Title = s["Clipboard_MenuRows"]; // P7 E
        ScreenshotsRow.Title = s["Clipboard_KeepScreenshots"];
        ScreenshotsRow.Caption = s["Clipboard_KeepScreenshotsCaption"];
        PastesRow.Title = s["Clipboard_KeepPastes"];
        PastesRow.Caption = s["Clipboard_KeepPastesCaption"];
        PasswordsRow.Title = s["Clipboard_SkipPasswordManagers"];
        PasswordsRow.Caption = s["Clipboard_SkipPasswordManagersCaption"];
        ClipboardClearRow.Title = s["Clipboard_ClearHistory"];
        ClipboardClearButton.Content = s["Clipboard_Clear"];
        ClipboardClearConfirmButton.Content = s["Clipboard_ClearEverything"];
        ClipboardKeepButton.Content = s["Clipboard_Keep"];

        foreach (var (row, toggle) in new[] { (LaunchRow, LaunchSwitch), (PasteRow, PasteSwitch), (SoundRow, SoundSwitch), (PanelRow, PanelSwitch), (ScreenshotsRow, ScreenshotsSwitch), (PastesRow, PastesSwitch), (PasswordsRow, PasswordsSwitch) })
        {
            AutomationProperties.SetName(toggle, row.Title);
        }

        AutomationProperties.SetName(LanguagePicker, LanguageRow.Title);
        AutomationProperties.SetName(InputPicker, InputRow.Title);
        AutomationProperties.SetName(KeepDictationPicker, KeepDictationRow.Title);
        AutomationProperties.SetName(KeepMeetingsPicker, KeepMeetingsRow.Title);
        AutomationProperties.SetName(ClipboardKeepPicker, ClipboardKeepRow.Title);
        AutomationProperties.SetName(ClipboardRowsPicker, ClipboardRowsRow.Title); // P7 E

        StylePicker.SetItems(s["General_MessageStyle"], [s["Style_Normal"], s["Style_Chat"]]);
        StylePicker.SelectionChanged += index =>
        {
            if (!loading)
            {
                services.Settings.MessageFormattingMode = index == 0 ? MessageFormattingMode.Normal : MessageFormattingMode.Chat;
            }
        };

        // P10 CLI: Agents.
        if (services.Agents is not null)
        {
            AgentsGroup.Visibility = Visibility.Visible;
            AgentsHeading.Text = s["Agents_Heading"];
            AgentsToolRow.Title = s["Agents_Tool"];
            AgentsSkillRow.Title = s["Agents_Skill"];
            AgentsFileRow.Title = s["Agents_SettingsFile"];
            AgentsFileRow.Caption = s["Agents_SettingsFileCaption"];
            AgentsFileButton.Content = s["Agents_ShowFile"];
            AutomationProperties.SetName(AgentsSkillSwitch, AgentsSkillRow.Title);
            LoadAgents();
        }

        services.Microphones.Changed += (_, _) => dispatcher.TryEnqueue(LoadMicrophones);
        services.Settings.Changed += key => dispatcher.TryEnqueue(Load);
        Load();
        RefreshPermissions();
    }

    /// <summary>"Expired history → Delete now": the host prunes recordings past their retention (spec 08 section 3.5).</summary>
    public event Action? DeleteExpiredRequested;

    /// <summary>"Clear the clipboard history → Clear everything": the host deletes the history.</summary>
    public event Action? ClipboardClearRequested;

    /// <summary>Reads the microphone privacy switch again (the window got focus; spec 05 section 4.2).</summary>
    public void RefreshPermissions()
    {
        var allowed = services.MicrophonePermission.IsAllowed();
        MicAllowedText.Visibility = allowed == true ? Visibility.Visible : Visibility.Collapsed;
        MicSettingsButton.Visibility = allowed == true ? Visibility.Collapsed : Visibility.Visible;
        MicAccessRow.Caption = allowed == false ? services.Strings["General_MicAccessDeniedCaption"] : services.Strings["General_MicAccessAllowedCaption"];
    }

    private void Load()
    {
        loading = true;
        try
        {
            var s = services.Strings;
            var settings = services.Settings;

            Fill(LanguagePicker, [s["Language_System"], s["Language_English"], s["Language_Ukrainian"]], Math.Max(0, Array.IndexOf(Languages, settings.AppLanguage)));
            LaunchSwitch.IsOn = settings.LaunchAtLogin;
            LoadMicrophones();
            PasteSwitch.IsOn = settings.AutoPaste;
            SoundSwitch.IsOn = settings.PlaySoundOnCompletion;
            StylePicker.SelectedIndex = settings.MessageFormattingMode == MessageFormattingMode.Normal ? 0 : 1;
            PanelSwitch.IsOn = settings.ShowLiveTranscriptModal;

            var retention = HistoryRetentionPolicyExtensions.All.Select(p => s["Retention_" + p]).ToList();
            Fill(KeepDictationPicker, retention, IndexOf(settings.DictationTranslationHistoryRetentionPolicy));
            Fill(KeepMeetingsPicker, retention, IndexOf(settings.MeetingHistoryRetentionPolicy));

            Fill(ClipboardKeepPicker, ClipboardRetentionExtensions.All.Select(r => s["Clipboard_Retention_" + r.RawValue()]).ToList(), (int)settings.ClipboardRetention);
            // P7 E: 5 / 10 / 15 / 20; a stored value outside the list shows no choice.
            Fill(ClipboardRowsPicker, ClipboardTrayList.VisibleRowChoices.Select(n => n.ToString(CultureInfo.CurrentCulture)).ToList(), ClipboardTrayList.VisibleRowChoices.ToList().IndexOf(settings.ClipboardMenuVisibleRows));
            ScreenshotsSwitch.IsOn = settings.ClipboardKeepScreenshots;
            PastesSwitch.IsOn = settings.ClipboardKeepDidunyPastes;
            PasswordsSwitch.IsOn = settings.ClipboardSkipPasswordManagers;
        }
        finally
        {
            loading = false;
        }
    }

    private void LoadMicrophones()
    {
        var wasLoading = loading;
        loading = true;
        try
        {
            var devices = services.Microphones.Devices;
            var names = new List<string> { services.Strings["General_SystemDefault"] };
            names.AddRange(devices.Select(d => d.Name));
            var preferred = services.Settings.PreferredDeviceUid;
            var index = preferred is null ? 0 : devices.ToList().FindIndex(d => d.Id == preferred) + 1;
            // A preferred device that is not plugged in reads as System Default; the setting stays.
            Fill(InputPicker, names, Math.Max(0, index));
        }
        finally
        {
            loading = wasLoading;
        }
    }

    private static int IndexOf(HistoryRetentionPolicy policy) =>
        HistoryRetentionPolicyExtensions.All.ToList().IndexOf(policy);

    private static void Fill(ComboBox box, List<string> labels, int selected)
    {
        if (!box.Items.Cast<object>().Select(o => o as string).SequenceEqual(labels))
        {
            box.Items.Clear();
            foreach (var label in labels)
            {
                box.Items.Add(label);
            }
        }

        box.SelectedIndex = Math.Clamp(selected, 0, labels.Count - 1);
    }

    private void OnLanguageChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!loading && LanguagePicker.SelectedIndex >= 0)
        {
            services.Settings.AppLanguage = Languages[LanguagePicker.SelectedIndex];
        }
    }

    private void OnLaunchToggled(object sender, RoutedEventArgs e)
    {
        if (!loading && services.Settings.LaunchAtLogin != LaunchSwitch.IsOn)
        {
            services.Settings.LaunchAtLogin = LaunchSwitch.IsOn;
            services.Startup.Apply(LaunchSwitch.IsOn);
        }
    }

    private void OnInputChanged(object sender, SelectionChangedEventArgs e)
    {
        if (loading || InputPicker.SelectedIndex < 0)
        {
            return;
        }

        var devices = services.Microphones.Devices;
        var index = InputPicker.SelectedIndex;
        services.Settings.PreferredDeviceUid = index == 0 || index > devices.Count ? null : devices[index - 1].Id;
    }

    private void OnPasteToggled(object sender, RoutedEventArgs e)
    {
        if (!loading)
        {
            services.Settings.AutoPaste = PasteSwitch.IsOn;
        }
    }

    private void OnSoundToggled(object sender, RoutedEventArgs e)
    {
        if (!loading)
        {
            services.Settings.PlaySoundOnCompletion = SoundSwitch.IsOn;
        }
    }

    private void OnPanelToggled(object sender, RoutedEventArgs e)
    {
        if (!loading)
        {
            services.Settings.ShowLiveTranscriptModal = PanelSwitch.IsOn;
        }
    }

    private void OnKeepDictationChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!loading && KeepDictationPicker.SelectedIndex >= 0)
        {
            services.Settings.DictationTranslationHistoryRetentionPolicy = HistoryRetentionPolicyExtensions.All[KeepDictationPicker.SelectedIndex];
        }
    }

    private void OnKeepMeetingsChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!loading && KeepMeetingsPicker.SelectedIndex >= 0)
        {
            services.Settings.MeetingHistoryRetentionPolicy = HistoryRetentionPolicyExtensions.All[KeepMeetingsPicker.SelectedIndex];
        }
    }

    private void OnClipboardKeepChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!loading && ClipboardKeepPicker.SelectedIndex >= 0)
        {
            services.Settings.ClipboardRetention = ClipboardRetentionExtensions.All[ClipboardKeepPicker.SelectedIndex];
        }
    }

    // P7 E: the tray Clipboard submenu shows this many rows (Q25).
    private void OnClipboardRowsChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!loading && ClipboardRowsPicker.SelectedIndex >= 0)
        {
            services.Settings.ClipboardMenuVisibleRows = ClipboardTrayList.VisibleRowChoices[ClipboardRowsPicker.SelectedIndex];
        }
    }

    private void OnClipboardToggled(object sender, RoutedEventArgs e)
    {
        if (loading)
        {
            return;
        }

        var settings = services.Settings;
        if (ReferenceEquals(sender, ScreenshotsSwitch) && settings.ClipboardKeepScreenshots != ScreenshotsSwitch.IsOn)
        {
            settings.ClipboardKeepScreenshots = ScreenshotsSwitch.IsOn;
        }
        else if (ReferenceEquals(sender, PastesSwitch) && settings.ClipboardKeepDidunyPastes != PastesSwitch.IsOn)
        {
            settings.ClipboardKeepDidunyPastes = PastesSwitch.IsOn;
        }
        else if (ReferenceEquals(sender, PasswordsSwitch) && settings.ClipboardSkipPasswordManagers != PasswordsSwitch.IsOn)
        {
            settings.ClipboardSkipPasswordManagers = PasswordsSwitch.IsOn;
        }
    }

    /// <summary>The question is in the row itself: "Clear" becomes "Clear everything" and "Keep" (focused).</summary>
    private void OnClipboardClear(object sender, RoutedEventArgs e)
    {
        ShowClipboardClearQuestion(true);
        ClipboardKeepButton.Focus(FocusState.Programmatic);
    }

    private void OnClipboardClearConfirm(object sender, RoutedEventArgs e)
    {
        ClipboardClearRequested?.Invoke();
        ShowClipboardClearQuestion(false);
    }

    private void OnClipboardKeep(object sender, RoutedEventArgs e) => ShowClipboardClearQuestion(false);

    private void ShowClipboardClearQuestion(bool asking)
    {
        ClipboardClearButton.Visibility = asking ? Visibility.Collapsed : Visibility.Visible;
        ClipboardClearConfirmButton.Visibility = asking ? Visibility.Visible : Visibility.Collapsed;
        ClipboardKeepButton.Visibility = asking ? Visibility.Visible : Visibility.Collapsed;
    }

    // P10 CLI: Mac AgentsGroup (AboutSettingsView.swift). Install adds bin\ to the user PATH; Remove takes it out.
    private void LoadAgents()
    {
        if (services.Agents is not { } agents)
        {
            return;
        }

        var s = services.Strings;
        var onPath = agents.ToolShipped && agents.ToolOnPath;
        AgentsToolRow.Caption = !agents.ToolShipped
            ? s["Agents_ToolDevCaption"]
            : onPath ? s.Format("Agents_ToolInstalledCaption", agents.ToolFolder) : s["Agents_ToolCaption"];
        AgentsToolButton.Content = onPath ? s["Agents_Remove"] : s["Agents_Install"];
        AgentsToolButton.IsEnabled = agents.ToolShipped;
        var names = agents.SkillAgents;
        AgentsSkillRow.Caption = s.Format("Agents_SkillCaption", names.Count == 0 ? s["Agents_NoneFound"] : string.Join(", ", names));
        var wasLoading = loading;
        loading = true;
        AgentsSkillSwitch.IsOn = agents.SkillEnabled;
        loading = wasLoading;
    }

    private void OnAgentsToolClick(object sender, RoutedEventArgs e)
    {
        if (services.Agents is { } agents)
        {
            agents.SetToolOnPath(!agents.ToolOnPath);
            LoadAgents();
        }
    }

    private void OnAgentsSkillToggled(object sender, RoutedEventArgs e)
    {
        if (!loading && services.Agents is { } agents && agents.SkillEnabled != AgentsSkillSwitch.IsOn)
        {
            agents.SkillEnabled = AgentsSkillSwitch.IsOn;
        }
    }

    private void OnAgentsShowFile(object sender, RoutedEventArgs e) => services.Agents?.ShowSettingsFile();

    private void OnOpenMicSettings(object sender, RoutedEventArgs e) => services.MicrophonePermission.OpenSettings();

    private void OnDeleteNow(object sender, RoutedEventArgs e) => DeleteExpiredRequested?.Invoke();
}
