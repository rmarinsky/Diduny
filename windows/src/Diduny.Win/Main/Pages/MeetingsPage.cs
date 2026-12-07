using Diduny.Win.Core.Presentation;
using Diduny.Win.Core.Settings;
using Diduny.Win.Main.Controls;
using Diduny.Win.Services;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using static Diduny.Win.Main.Pages.SettingsLayout;

namespace Diduny.Win.Main.Pages;

/// <summary>
/// Port of: MeetingSettingsView, Recording tab (Diduny/Features/Settings/MeetingSettingsView.swift) and its Audio
/// sub-page AudioSettingsView (Diduny/Features/Settings/AudioSettingsView.swift), v1 scope (spec 05 sections 1.3, 5):
/// the Recording tab only, so there is no tab bar (Calendar is P7, Notes P6).
/// <para>Meetings: Engine (the meeting engine, opens Modes), Sound (Record, levels), Stop after silence, a link to Audio.
/// Audio: Record, Microphone level, System audio level, the microphone. Every change is written at once.</para>
/// <para>Not here: the Test / Capture / Play buttons and the level meters (they need live capture from the audio
/// layer; they come with the meeting wiring), and Speaker labels on this PC (P6, spec 03 section 7).</para>
/// </summary>
public sealed partial class MeetingsPage : UserControl
{
    private readonly MainWindowServices services;
    private readonly Localizer s;
    private readonly DispatcherQueue dispatcher;
    private bool loading;
    private bool showingAudio;
    private bool reloadQueued;
    private readonly CalendarSettingsSection? calendarSection; // P7 A
    private MeetingsTab tab; // P7 A: Calendar (default with a provider), Recording; P7 E: Notes
    private NotesComposition? notes; // P7 E
    private NotesSettingsPage? notesPage; // P7 E: one instance, so typing in it keeps the focus
    private ScrollViewer? notesRoot;
    private string? notesTabs;

    public MeetingsPage(MainWindowServices services)
    {
        this.services = services;
        s = services.Strings;
        dispatcher = DispatcherQueue.GetForCurrentThread();
        AutomationProperties.SetName(this, s["Meetings_Title"]);
        services.Settings.Changed += _ => dispatcher.TryEnqueue(QueueReload);
        services.Microphones.Changed += (_, _) => dispatcher.TryEnqueue(QueueReload);
        // P7 A: the Calendar tab (spec 12 section 3.1). Release builds with no configured provider have no tab bar.
        if (services.Calendar is { } calendar && (calendar.Config.AnyConfigured || services.Channel == AppChannel.Dev))
        {
            calendarSection = new CalendarSettingsSection(calendar, s, services.Clipboard, () => XamlRoot, () => ActualTheme);
            calendar.Connection.Changed += () => dispatcher.TryEnqueue(QueueReload);
            calendar.ConnectingChanged += () => dispatcher.TryEnqueue(QueueReload);
        }

        tab = calendarSection is null ? MeetingsTab.Recording : MeetingsTab.Calendar;

        if (services.CalendarReminders is { } reminders) // P7 B
        {
            reminders.Changed += () => dispatcher.TryEnqueue(QueueReload);
            reminders.Reminders.Changed += () => dispatcher.TryEnqueue(QueueReload);
        }

        Build();
    }

    /// <summary>"Open Modes": the host shows Modes & shortcuts with the Meeting row open (Mac requestedModesExpander).</summary>
    public event Action? OpenModesRequested;

    private SettingsStore Settings => services.Settings;

    /// <summary>P7 E: the Notes tab (spec 12 sections 3.6, 11.3) hosts the notes settings.</summary>
    public void UseNotes(NotesComposition composition)
    {
        notes = composition;
        Build();
    }

    /// <summary>P7 E: Notes › Settings opens Meetings › Notes (spec 12 section 11.4).</summary>
    public void ShowNotesTab()
    {
        if (notes is null)
        {
            return;
        }

        showingAudio = false;
        tab = MeetingsTab.Notes;
        Build();
    }

    /// <summary>P7 B: the tray timeline opens Meetings › Calendar (spec 12 section 5.2).</summary>
    public void ShowCalendarTab()
    {
        if (calendarSection is null)
        {
            return;
        }

        showingAudio = false;
        tab = MeetingsTab.Calendar;
        Build();
    }

    /// <summary>Shows the Audio sub-page (true) or Meetings (false).</summary>
    public void ShowAudio(bool audio)
    {
        showingAudio = audio;
        Build();
    }

    private void QueueReload()
    {
        if (reloadQueued)
        {
            return;
        }

        reloadQueued = true;
        dispatcher.TryEnqueue(DispatcherQueuePriority.Low, () =>
        {
            reloadQueued = false;
            Build();
        });
    }

    private void Build()
    {
        loading = true;
        try
        {
            Content = showingAudio ? AudioPage() : Tabs().Count < 2 ? MeetingsContent() : TabbedContent(); // P7 A, P7 E
        }
        finally
        {
            loading = false;
        }
    }

    // MARK: Meetings (Recording tab)

    private ScrollViewer MeetingsContent()
    {
        // OPEN-QUESTION: the Mac subtitle names Calendar and Notes too; v1 has only recording, so the subtitle says that.
        var (root, column) = Page(s["Meetings_Title"], s["Meetings_Subtitle"], "section.meetings");

        column.Children.Add(GroupHeading(s["Meetings_EngineGroup"], first: true));
        var engine = new SettingsRow { Title = s["Meetings_EngineRow"], Caption = s["Meetings_EngineCaption"], ShowsHairline = false };
        // Decision 12 (Mac): the meeting engine lives in Modes > Meeting; this row shows it and opens it.
        // OPEN-QUESTION Q3: cloud only in v1, so the value is always "Cloud".
        engine.Controls.Add(new TextBlock { Text = s["Live_SegmentCloud"], Style = Style("MetaTextStyle"), FontSize = Res<double>("BodyFontSize"), VerticalAlignment = VerticalAlignment.Center });
        var openModes = new Button { Content = s["Meetings_OpenModes"], Style = Style("ChipButtonStyle") };
        AutomationProperties.SetAutomationId(openModes, "meetings.openModes");
        openModes.Click += (_, _) => OpenModesRequested?.Invoke();
        engine.Controls.Add(openModes);
        column.Children.Add(engine);

        column.Children.Add(Spaced(GroupHeading(s["Meetings_SoundGroup"])));
        column.Children.Add(SourceRow());
        AddGainRows(column);
        column.Children.Add(SilenceRow(services, () => loading, last: false));

        var audio = new SettingsRow { Title = s["Meetings_AudioRow"], Caption = s["Meetings_AudioCaption"], ShowsHairline = false };
        var openAudio = new Button { Content = s["Meetings_OpenAudio"], Style = Style("ChipButtonStyle") };
        AutomationProperties.SetAutomationId(openAudio, "meetings.openAudio");
        openAudio.Click += (_, _) => ShowAudio(true);
        audio.Controls.Add(openAudio);
        column.Children.Add(audio);

        return root;
    }

    // P7 A: the tab bar (spec 12 section 3.1). Calendar (default, only with a provider), Recording and (P7 E) Notes.
    private List<MeetingsTab> Tabs()
    {
        var tabs = new List<MeetingsTab>();
        if (calendarSection is not null)
        {
            tabs.Add(MeetingsTab.Calendar);
        }

        tabs.Add(MeetingsTab.Recording);
        if (notes is not null)
        {
            tabs.Add(MeetingsTab.Notes);
        }

        return tabs;
    }

    private ScrollViewer TabbedContent()
    {
        ScrollViewer root;
        StackPanel column;
        if (!Tabs().Contains(tab))
        {
            tab = MeetingsTab.Recording;
        }

        if (tab == MeetingsTab.Notes)
        {
            // P7 E: built once (and again only when the tabs change); a settings change must not rebuild it under the cursor.
            var signature = string.Join(",", Tabs());
            if (notesRoot is null || notesTabs != signature)
            {
                (notesRoot, column) = Page(s["Meetings_Title"], s["Calendar_PageSubtitle"], "section.meetings");
                column.Children.Add(TabBar());
                notesPage ??= new NotesSettingsPage(notes!, embedded: true);
                (notesPage.Parent as Panel)?.Children.Remove(notesPage);
                column.Children.Add(notesPage);
                notesTabs = signature;
            }

            return notesRoot;
        }

        if (tab == MeetingsTab.Calendar)
        {
            (root, column) = Page(s["Meetings_Title"], s["Calendar_PageSubtitle"], "section.meetings");
            column.Children.Add(TabBar());
            calendarSection!.Build(column, () => loading);

            // P7 B: Reminders, Joining and Tray (spec 12 section 3.3), only when a calendar is connected.
            if (services.CalendarReminders is { } reminders)
            {
                Calendar.CalendarReminderGroups.Add(column, reminders, s, () => loading, () => OpenModesRequested?.Invoke());
            }

            return root;
        }

        root = MeetingsContent();
        column = (StackPanel)root.Content;
        column.Children.OfType<TextBlock>().ElementAt(1).Text = s["Calendar_PageSubtitle"];
        column.Children.Insert(2, TabBar());
        return root;
    }

    private SegmentedControl TabBar()
    {
        var list = Tabs();
        var tabs = new SegmentedControl { HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 0, 0, 16) };
        tabs.SetItems(s["Meetings_Title"], [.. list.Select(t => s[t switch
        {
            MeetingsTab.Calendar => "Calendar_TabCalendar",
            MeetingsTab.Notes => "Calendar_TabNotes",
            _ => "Calendar_TabRecording",
        }])]);
        tabs.SelectedIndex = list.IndexOf(tab);
        AutomationProperties.SetAutomationId(tabs, "meetings.tabs");
        tabs.SelectionChanged += index =>
        {
            if (index >= 0 && index < list.Count && list[index] != tab)
            {
                tab = list[index];
                QueueReload();
            }
        };
        return tabs;
    }

    // MARK: Audio sub-page

    private ScrollViewer AudioPage()
    {
        var (root, column) = Page(s["Audio_Title"], s["Meetings_AudioCaption"], "section.audioDictation");
        // The Mac back button "‹ Meetings" above the title.
        var back = new Button { Style = Style("ChipButtonStyle"), Margin = new Thickness(0, 0, 0, 10) };
        var backContent = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        backContent.Children.Add(new FontIcon { Glyph = "", FontSize = 10, FontFamily = Res<Microsoft.UI.Xaml.Media.FontFamily>("SymbolThemeFontFamily"), VerticalAlignment = VerticalAlignment.Center });
        backContent.Children.Add(new TextBlock { Text = s["Section_Meetings"], VerticalAlignment = VerticalAlignment.Center });
        back.Content = backContent;
        AutomationProperties.SetName(back, s["Section_Meetings"]);
        AutomationProperties.SetAutomationId(back, "audio.back");
        back.Click += (_, _) => ShowAudio(false);
        column.Children.Insert(0, back);

        column.Children.Add(GroupHeading(s["Audio_MeetingsGroup"], first: true));
        column.Children.Add(SourceRow());
        AddGainRows(column);
        column.Children.Add(MicrophoneRow());
        AddSpeakerLabelsGroup(column);
        return root;
    }

    /// <summary>
    /// P6 S4. Port of: SpeakerLabelsGroup (Diduny/Features/Settings/SpeakerLabelsSection.swift) on a Mac without voice
    /// detection: the switch shows disabled and off (spec 11 section 6.4). OPEN-QUESTION Q33: no voice model in P6, so
    /// <c>speakerIdentificationEnabled</c> is not read or written and there is no voice-profile row.
    /// </summary>
    private void AddSpeakerLabelsGroup(StackPanel column)
    {
        column.Children.Add(Spaced(GroupHeading(s["Speakers_Group"])));
        var row = new SettingsRow { Title = s["Speakers_Identify"], Caption = s["Speakers_Caption"], ShowsHairline = false };
        var identify = Switch(s["Speakers_Identify"], _ => { }, () => true);
        identify.IsOn = false;
        identify.IsEnabled = false;
        AutomationProperties.SetAutomationId(identify, "audio.speakers.identify");
        row.Controls.Add(identify);
        column.Children.Add(row);
    }

    // MARK: Rows

    private static FrameworkElement Spaced(FrameworkElement heading)
    {
        heading.Margin = new Thickness(0, 18, 0, 8);
        return heading;
    }

    private SettingsRow SourceRow()
    {
        var row = new SettingsRow { Title = s["Audio_Record"] };
        var picker = new SegmentedControl();
        picker.SetItems(s["Audio_Record"], [s["Audio_SystemOnly"], s["Audio_SystemMic"]]);
        picker.SelectedIndex = Settings.MeetingAudioSource == MeetingAudioSource.SystemOnly ? 0 : 1;
        AutomationProperties.SetAutomationId(picker, "audio.meeting.source");
        picker.SelectionChanged += index =>
        {
            if (!loading)
            {
                Settings.MeetingAudioSource = index == 0 ? MeetingAudioSource.SystemOnly : MeetingAudioSource.SystemPlusMicrophone;
            }
        };
        row.Controls.Add(picker);
        return row;
    }

    private void AddGainRows(StackPanel column)
    {
        if (MeetingPresentation.ShowsMicrophoneLevel(Settings.MeetingAudioSource))
        {
            column.Children.Add(GainRow(s["Audio_MicLevel"], "audio.meeting.micLevel", Settings.MeetingMicGain, v => Settings.MeetingMicGain = v));
        }

        column.Children.Add(GainRow(s["Audio_SystemLevel"], "audio.meeting.systemLevel", Settings.MeetingSystemGain, v => Settings.MeetingSystemGain = v));
    }

    /// <summary>Port of: AudioSettingsView.gainRow: slider 0...2 step 0.05, width 129, the percentage (meta, min 36).
    /// The value is saved when the drag ends (Mac <c>onEditingChanged</c>), not on every step.</summary>
    private SettingsRow GainRow(string title, string automationId, double value, Action<double> save)
    {
        var row = new SettingsRow { Title = title };
        var percent = new TextBlock { Text = MeetingPresentation.GainPercent(value), Style = Style("MetaTextStyle"), MinWidth = 36, TextAlignment = TextAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
        var slider = new Slider { Minimum = 0, Maximum = 2, StepFrequency = 0.05, Width = 129, Value = value, VerticalAlignment = VerticalAlignment.Center };
        AutomationProperties.SetName(slider, title);
        AutomationProperties.SetAutomationId(slider, automationId);
        AutomationProperties.SetAutomationId(percent, automationId + ".value");
        slider.ValueChanged += (_, e) => percent.Text = MeetingPresentation.GainPercent(e.NewValue);
        void Commit()
        {
            if (!loading)
            {
                save(Math.Round(slider.Value, 2));
            }
        }

        slider.PointerCaptureLost += (_, _) => Commit();
        slider.KeyUp += (_, _) => Commit();
        row.Controls.Add(slider);
        row.Controls.Add(percent);
        return row;
    }

    /// <summary>The meeting microphone: the same Input as General (Mac <c>preferredDeviceUID</c>, shared with dictation).</summary>
    private SettingsRow MicrophoneRow()
    {
        var row = new SettingsRow { Title = s["Audio_Microphone"], Caption = s["Audio_MicrophoneCaption"], ShowsHairline = false };
        var devices = services.Microphones.Devices;
        var box = new ComboBox { MinWidth = 220, VerticalAlignment = VerticalAlignment.Center };
        box.Items.Add(s["General_SystemDefault"]);
        foreach (var device in devices)
        {
            box.Items.Add(device.Name);
        }

        var preferred = Settings.PreferredDeviceUid;
        box.SelectedIndex = Math.Max(0, preferred is null ? 0 : devices.ToList().FindIndex(d => d.Id == preferred) + 1);
        AutomationProperties.SetName(box, s["Audio_Microphone"]);
        AutomationProperties.SetAutomationId(box, "audio.meeting.microphone");
        box.SelectionChanged += (_, _) =>
        {
            if (!loading && box.SelectedIndex >= 0)
            {
                Settings.PreferredDeviceUid = box.SelectedIndex == 0 || box.SelectedIndex > devices.Count ? null : devices[box.SelectedIndex - 1].Id;
            }
        };
        row.Controls.Add(box);
        return row;
    }

    /// <summary>
    /// Port of: ModeExpanders.silenceRow (Diduny/Features/Settings/Modes/ModeExpanders.swift) for the meeting: a switch
    /// and the seconds (30, 60, 120 and a stored value), the seconds disabled while off. Shared with Modes > Meeting.
    /// On by default (P6 S1, spec 11 section 8): an active call holds the stop.
    /// </summary>
    internal static SettingsRow SilenceRow(MainWindowServices services, Func<bool> loading, bool last)
    {
        var s = services.Strings;
        var settings = services.Settings;
        var row = new SettingsRow { Title = s["Meetings_StopAfterSilence"], ShowsHairline = !last };
        var toggle = Switch(s["Meetings_StopAfterSilence"], on => settings.MeetingSilenceAutoStopEnabled = on, loading);
        toggle.IsOn = settings.MeetingSilenceAutoStopEnabled;
        AutomationProperties.SetAutomationId(toggle, "meeting.silence");
        var options = MeetingPresentation.SilenceOptions(settings.MeetingSilenceAutoStopSeconds);
        var seconds = new ComboBox { IsEnabled = toggle.IsOn, VerticalAlignment = VerticalAlignment.Center, MinWidth = 90 };
        foreach (var option in options)
        {
            seconds.Items.Add(s.Format("Meetings_Seconds", (int)option));
        }

        seconds.SelectedIndex = options.ToList().IndexOf(settings.MeetingSilenceAutoStopSeconds);
        AutomationProperties.SetName(seconds, s["Meetings_StopAfterSilence"]);
        AutomationProperties.SetAutomationId(seconds, "meeting.silenceSeconds");
        seconds.SelectionChanged += (_, _) =>
        {
            if (!loading() && seconds.SelectedIndex >= 0)
            {
                settings.MeetingSilenceAutoStopSeconds = options[seconds.SelectedIndex];
            }
        };
        row.Controls.Add(toggle);
        row.Controls.Add(seconds);
        return row;
    }
}

/// <summary>The tabs of the Meetings page (spec 12 section 3.1).</summary>
internal enum MeetingsTab
{
    Calendar,
    Recording,
    Notes,
}
