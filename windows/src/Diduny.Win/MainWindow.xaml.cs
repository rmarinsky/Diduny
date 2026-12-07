using System.Runtime.InteropServices;
using Diduny.Win.Main;
using Diduny.Win.Main.Pages;
using Diduny.Win.Services;
using Microsoft.UI;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.UI;

namespace Diduny.Win;

/// <summary>
/// The main window (spec 05 sections 1 and 6): 1000 x 680 epx minimum, centred on first open, caption buttons on the
/// right, content under the title bar, Close hides to the tray. Sidebar with the Mac sections in the Mac order; the
/// pages come from <see cref="UsePages"/> (P1: Recordings, General, Account) or <see cref="SetPage"/>.
/// </summary>
public sealed partial class MainWindow : Window
{
    private const int MinWidth = 1000;
    private const int MinHeight = 680;

    private readonly Localizer strings;
    private readonly Dictionary<MainSection, UIElement> pages = [];
    private readonly Dictionary<MainSection, Button> rows = [];

    public MainWindow(Localizer strings)
    {
        this.strings = strings;
        InitializeComponent();
        Title = strings["AppName"];
        BrandName.Text = strings["AppName"];
        ProBadgeText.Text = strings["Sidebar_Pro"];
        StartRecordingText.Text = strings["Sidebar_StartRecording"];
        StartRecordingShortcut.Text = strings["Sidebar_DictationKey"];
        AutomationProperties.SetName(StartRecordingButton, strings["Sidebar_StartRecording"]);
        AutomationProperties.SetHelpText(StartRecordingButton, strings["Sidebar_DictationKey"]);
        BuildSidebar();

        ExtendsContentIntoTitleBar = true;
        SetTitleBar(TitleBarDragRegion);
        AppWindow.SetIcon(Path.Combine(AppContext.BaseDirectory, "Assets", "Diduny.ico"));

        var scale = GetDpiForWindow(WinRT.Interop.WindowNative.GetWindowHandle(this)) / 96.0;
        if (AppWindow.Presenter is OverlappedPresenter presenter)
        {
            presenter.PreferredMinimumWidth = (int)Math.Round(MinWidth * scale);
            presenter.PreferredMinimumHeight = (int)Math.Round(MinHeight * scale);
        }

        var area = DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Primary).WorkArea;
        var w = (int)Math.Round(MinWidth * scale);
        var h = (int)Math.Round(MinHeight * scale);
        AppWindow.MoveAndResize(new Windows.Graphics.RectInt32(area.X + ((area.Width - w) / 2), area.Y + ((area.Height - h) / 2), w, h));

        RootView.ActualThemeChanged += (_, _) => ApplyCaptionColors();
        ApplyCaptionColors();
        AppWindow.Closing += OnClosing;
        ShowSection(MainSections.Default);
    }

    /// <summary>Set when the app exits from the tray: the window then really closes.</summary>
    public bool IsExiting { get; set; }

    /// <summary>The window hid instead of closing.</summary>
    public event Action? HiddenToTray;

    /// <summary>The sidebar footer "Start recording" was clicked: toggle dictation (spec 05 section 1.2).</summary>
    public event Action? StartRecordingRequested;

    /// <summary>The page on screen changed.</summary>
    public event Action<MainSection>? SectionChanged;

    public MainSection CurrentSection { get; private set; } = MainSection.Recordings;

    /// <summary>The P1 pages after <see cref="UsePages"/>; null before.</summary>
    public RecordingsPage? RecordingsPage { get; private set; }

    public GeneralPage? GeneralPage { get; private set; }

    public AccountPage? AccountPage { get; private set; }

    public ModesPage? ModesPage { get; private set; }

    /// <summary>Meetings (P3) with its Audio sub-page.</summary>
    public MeetingsPage? MeetingsPage { get; private set; }

    /// <summary>P5 S1: Engines (Local models, Providers); null without the engine services.</summary>
    public Main.Pages.Engines.EnginesPage? EnginesPage { get; private set; }

    /// <summary>The current dictation binding for the footer, for example "Right Alt" (spec 05 section 1.2).</summary>
    public string DictationShortcutText
    {
        get => StartRecordingShortcut.Text;
        set
        {
            StartRecordingShortcut.Text = value;
            AutomationProperties.SetHelpText(StartRecordingButton, value);
        }
    }

    /// <summary>Shows the PRO badge under the brand name (paid plan, P4).</summary>
    public bool ShowsProBadge
    {
        get => ProBadge.Visibility == Visibility.Visible;
        set => ProBadge.Visibility = value ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>Light, Dark, or Default (follow Windows). The demo uses it for screenshots.</summary>
    public ElementTheme Theme
    {
        get => RootView.RequestedTheme;
        set => RootView.RequestedTheme = value;
    }

    /// <summary>Builds the P1 pages (Recordings, General, Account) on the given services.</summary>
    public void UsePages(MainWindowServices services)
    {
        RecordingsPage = new RecordingsPage(services);
        GeneralPage = new GeneralPage(services);
        AccountPage = new AccountPage(services);
        SetPage(MainSection.Recordings, RecordingsPage);
        SetPage(MainSection.General, GeneralPage);
        SetPage(MainSection.Account, AccountPage);
        var modes = new ModesPage(services);
        ModesPage = modes;
        SetPage(MainSection.Modes, modes);
        SetPage(MainSection.Languages, new LanguagesPage(services));

        // P5 S2: Vocabulary (Words tab) and the Modes signed-out notice's "Sign in".
        SetPage(MainSection.Vocabulary, new VocabularyPage(services));
        modes.OpenAccountRequested += () => ShowSection(MainSection.Account);
        MeetingsPage = new MeetingsPage(services);
        MeetingsPage.OpenModesRequested += () =>
        {
            modes.Expand(Core.Shortcuts.ShortcutAction.Meeting);
            ShowSection(MainSection.Modes);
        };
        SetPage(MainSection.Meetings, MeetingsPage);
        SetPage(MainSection.About, new AboutPage(services));
        // P5 S1
        if (services.Engines is { } engines)
        {
            EnginesPage = new Main.Pages.Engines.EnginesPage(services, engines);
            SetPage(MainSection.Models, EnginesPage);
        }

        Activated += (_, args) =>
        {
            // Spec 05 section 4.2: check the microphone switch again when the window gets focus.
            if (args.WindowActivationState != WindowActivationState.Deactivated)
            {
                GeneralPage?.RefreshPermissions();
            }
        };
    }

    /// <summary>Puts a page behind a section and enables its sidebar row (later phases add their pages this way).</summary>
    public void SetPage(MainSection section, UIElement page)
    {
        pages[section] = page;
        if (rows.TryGetValue(section, out var row))
        {
            row.IsEnabled = true;
        }

        if (CurrentSection == section)
        {
            ShowSection(section);
        }
    }

    /// <summary>Selects a section (tray "Recordings", "Settings…" = General). A section without a page shows nothing new.</summary>
    public void ShowSection(MainSection section)
    {
        if (!pages.TryGetValue(section, out var page))
        {
            if (pages.Count > 0)
            {
                return;
            }

            page = null!;
        }

        CurrentSection = section;
        PageHost.Content = page;
        UpdateRowSelection();
        SectionChanged?.Invoke(section);
    }

    public void ShowAndActivate()
    {
        AppWindow.Show();
        Activate();
    }

    private void BuildSidebar()
    {
        var settingsCaptionAdded = false;
        foreach (var info in MainSections.All)
        {
            if (info.Availability == SectionAvailability.Hidden)
            {
                continue;
            }

            if (info.IsSettings && !settingsCaptionAdded)
            {
                settingsCaptionAdded = true;
                SidebarRows.Children.Add(new TextBlock
                {
                    Text = strings["Sidebar_Settings"],
                    FontSize = 12,
                    Margin = new Thickness(4, 14, 0, 4),
                    Style = (Style)Application.Current.Resources["MetaTextStyle"],
                });
            }

            var label = strings[info.LabelKey];
            var content = new StackPanel { Orientation = Orientation.Horizontal };
            content.Children.Add(new FontIcon
            {
                Glyph = info.Glyph,
                FontSize = 14,
                Width = 18,
                Margin = new Thickness(0, 0, 8, 0),
                FontFamily = (FontFamily)Application.Current.Resources["SymbolThemeFontFamily"],
            });
            content.Children.Add(new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis });
            var row = new Button
            {
                Content = content,
                Style = (Style)Application.Current.Resources["SidebarRowButtonStyle"],
                // Ready rows work at once; Later rows wait for their page (P2-P4) unless a page is set.
                IsEnabled = info.Availability == SectionAvailability.Ready && pages.ContainsKey(info.Section),
                Tag = info.Section,
            };
            AutomationProperties.SetName(row, label);
            AutomationProperties.SetAutomationId(row, "Sidebar " + label);
            row.Click += (_, _) => ShowSection(info.Section);
            rows[info.Section] = row;
            SidebarRows.Children.Add(row);
        }
    }

    private void UpdateRowSelection()
    {
        foreach (var (section, row) in rows)
        {
            var selected = section == CurrentSection;
            row.Background = selected ? ThemeBrush("AccentFillBrush") : new SolidColorBrush(Colors.Transparent);
            row.Foreground = selected ? new SolidColorBrush(Colors.White) : ThemeBrush("TextBrush");
            if (row.Content is StackPanel { Children: [FontIcon icon, ..] })
            {
                icon.Foreground = selected ? new SolidColorBrush(Colors.White) : ThemeBrush("SecondaryTextBrush");
            }
        }
    }

    private Brush ThemeBrush(string key) => Main.Controls.ThemeBrushes.Get(RootView, key);

    private void ApplyCaptionColors()
    {
        UpdateRowSelection();
        var dark = RootView.ActualTheme == ElementTheme.Dark;
        var bar = AppWindow.TitleBar;
        bar.ButtonBackgroundColor = Colors.Transparent;
        bar.ButtonInactiveBackgroundColor = Colors.Transparent;
        bar.ButtonForegroundColor = dark ? Color.FromArgb(255, 245, 245, 247) : Color.FromArgb(255, 29, 29, 31);
        bar.ButtonInactiveForegroundColor = dark ? Color.FromArgb(255, 166, 166, 173) : Color.FromArgb(255, 99, 99, 106);
        bar.ButtonHoverBackgroundColor = dark ? Color.FromArgb(0x14, 255, 255, 255) : Color.FromArgb(0x14, 0, 0, 0);
        bar.ButtonHoverForegroundColor = bar.ButtonForegroundColor;
        bar.ButtonPressedBackgroundColor = dark ? Color.FromArgb(0x24, 255, 255, 255) : Color.FromArgb(0x24, 0, 0, 0);
        bar.ButtonPressedForegroundColor = bar.ButtonForegroundColor;
    }

    private void OnStartRecordingClick(object sender, RoutedEventArgs e) => StartRecordingRequested?.Invoke();

    private void OnClosing(AppWindow sender, AppWindowClosingEventArgs args)
    {
        if (IsExiting)
        {
            RecordingsPage?.StopPlayback();
            return;
        }

        // Spec 05 section 6.2: cancel the close, hide; recording, hotkeys and the tray keep working.
        args.Cancel = true;
        RecordingsPage?.StopPlayback();
        sender.Hide();
        HiddenToTray?.Invoke();
    }

    [LibraryImport("user32.dll")]
    private static partial uint GetDpiForWindow(nint hwnd);
}
