using System.Globalization;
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
/// app language, launch at login, microphone input, paste, sound, message style, open the panel, Esc cancel and keep
/// audio, microphone permission, retention, delete expired history.
/// Not here in P1: "Show the recording in" (Windows has only the edge panel in v1), the Mic Test button, Help >
/// Setup guide (onboarding is P4) and Clipboard (P5).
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
        // OPEN-QUESTION: the Mac has "Cancel recording" and "Keep the audio when cancelled" on Modes & shortcuts, which
        // is P2 on Windows; P1 ships cancel-esc, so the rows live here until the Shortcuts page exists.
        CancelRow.Title = s["General_CancelRecording"];
        CancelRow.Caption = s["General_CancelCaption"];
        KeepAudioRow.Title = s["General_KeepAudio"];

        PermissionsHeading.Text = s["General_Permissions"];
        MicAccessRow.Title = s["General_MicAccess"];
        MicSettingsButton.Content = s["General_OpenWindowsSettings"];
        MicAllowedText.Text = s["General_MicAllowed"];

        HistoryHeading.Text = s["General_History"];
        KeepDictationRow.Title = s["General_KeepDictation"];
        KeepMeetingsRow.Title = s["General_KeepMeetings"];
        ExpiredRow.Title = s["General_ExpiredHistory"];
        DeleteNowButton.Content = s["General_DeleteNow"];

        foreach (var (row, toggle) in new[] { (LaunchRow, LaunchSwitch), (PasteRow, PasteSwitch), (SoundRow, SoundSwitch), (PanelRow, PanelSwitch), (KeepAudioRow, KeepAudioSwitch) })
        {
            AutomationProperties.SetName(toggle, row.Title);
        }

        AutomationProperties.SetName(LanguagePicker, LanguageRow.Title);
        AutomationProperties.SetName(InputPicker, InputRow.Title);
        AutomationProperties.SetName(EscPicker, CancelRow.Title);
        AutomationProperties.SetName(KeepDictationPicker, KeepDictationRow.Title);
        AutomationProperties.SetName(KeepMeetingsPicker, KeepMeetingsRow.Title);

        StylePicker.SetItems(s["General_MessageStyle"], [s["Style_Normal"], s["Style_Chat"]]);
        StylePicker.SelectionChanged += index =>
        {
            if (!loading)
            {
                services.Settings.MessageFormattingMode = index == 0 ? MessageFormattingMode.Normal : MessageFormattingMode.Chat;
            }
        };

        services.Microphones.Changed += (_, _) => dispatcher.TryEnqueue(LoadMicrophones);
        services.Settings.Changed += key => dispatcher.TryEnqueue(Load);
        Load();
        RefreshPermissions();
    }

    /// <summary>"Expired history → Delete now": the host prunes recordings past their retention (spec 08 section 3.5).</summary>
    public event Action? DeleteExpiredRequested;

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

            var esc = new List<string> { s["General_EscOff"] };
            esc.AddRange(Enumerable.Range(1, 3).Select(n => string.Format(CultureInfo.InvariantCulture, s["General_EscCount"], n)));
            Fill(EscPicker, esc, settings.EscapeCancelEnabled ? settings.EscapeCancelPressCount : 0);
            KeepAudioSwitch.IsOn = settings.EscapeCancelSaveAudio;
            KeepAudioSwitch.IsEnabled = settings.EscapeCancelEnabled;

            var retention = HistoryRetentionPolicyExtensions.All.Select(p => s["Retention_" + p]).ToList();
            Fill(KeepDictationPicker, retention, IndexOf(settings.DictationTranslationHistoryRetentionPolicy));
            Fill(KeepMeetingsPicker, retention, IndexOf(settings.MeetingHistoryRetentionPolicy));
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

    private void OnEscChanged(object sender, SelectionChangedEventArgs e)
    {
        if (loading || EscPicker.SelectedIndex < 0)
        {
            return;
        }

        var index = EscPicker.SelectedIndex;
        services.Settings.EscapeCancelEnabled = index > 0;
        if (index > 0)
        {
            services.Settings.EscapeCancelPressCount = index;
        }
    }

    private void OnKeepAudioToggled(object sender, RoutedEventArgs e)
    {
        if (!loading)
        {
            services.Settings.EscapeCancelSaveAudio = KeepAudioSwitch.IsOn;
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

    private void OnOpenMicSettings(object sender, RoutedEventArgs e) => services.MicrophonePermission.OpenSettings();

    private void OnDeleteNow(object sender, RoutedEventArgs e) => DeleteExpiredRequested?.Invoke();
}
