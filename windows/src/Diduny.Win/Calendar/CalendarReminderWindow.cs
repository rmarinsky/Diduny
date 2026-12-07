using Diduny.Win.Core.Calendar;
using Diduny.Win.Core.Calendar.Reminders;
using Diduny.Win.Core.Logging;
using Diduny.Win.Core.Meetings;
using Diduny.Win.Core.Meetings.Detection;
using Diduny.Win.EdgePanel;
using Diduny.Win.Native.Overlay;
using Diduny.Win.Native.Shell;
using Diduny.Win.Services;
using Microsoft.UI;
using Microsoft.UI.Text;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.Graphics;
using Windows.System;

namespace Diduny.Win.Calendar;

/// <summary>Which reminder window (spec 12 section 4.2).</summary>
internal enum ReminderWindowKind
{
    /// <summary>Before the meeting: 420 epx, no activation, centred on the monitor under the cursor.</summary>
    HeadsUp,

    /// <summary>At the start: borderless, topmost, covering the monitor under the cursor; Esc dismisses (Q58).</summary>
    FullScreen,

    /// <summary>At the start: a 560 × 620 epx topmost window that activates.</summary>
    Small,
}

/// <summary>What the reminder buttons do (the composition wires them to the scheduler and the join flow).</summary>
internal interface IReminderActions
{
    CalendarReminderPreferences Preferences { get; }

    /// <summary>The meeting's "Starts in" defaults (Settings › Modes › Meeting).</summary>
    MeetingPromptDefaults MeetingDefaults { get; }

    /// <summary>Cloud is possible: signed in and quota left.</summary>
    bool CloudPossible { get; }

    /// <summary>A Whisper model is downloaded.</summary>
    bool LocalReady { get; }

    void Join(CalendarMeeting meeting, bool record, bool? localOverride);

    void CopyLink(CalendarMeeting meeting);

    void Snooze(IReadOnlyList<CalendarMeeting> meetings, int minutes);

    /// <summary>The start reminder acknowledges its meetings; the heads-up only closes.</summary>
    void Dismissed(ReminderWindowKind kind, IReadOnlyList<CalendarMeeting> meetings);

    void DownloadModel();

    /// <summary>The full-screen reminder is visible: the keyboard hook turns one plain Esc into Dismiss (Q58).</summary>
    void ArmEscape(bool armed);
}

// Port of: CalendarReminderView, CalendarReminderController.show / showEarly / close
// (Diduny/Features/Calendar/CalendarReminderController.swift).
/// <summary>
/// One reminder window. The content is the Mac content: color dot, status line, calendar; the title; service and
/// schedule; location; people; agenda; "Also starting"; the buttons and the footer. Hide names hides the title, people
/// and agenda. <see cref="Refresh"/> redraws it (every 15 s). UI thread only.
/// </summary>
internal sealed class CalendarReminderWindow : IDisposable
{
    private const int MaxPeople = 16;

    private readonly CalendarTextFormatter text;
    private readonly IReminderActions actions;
    private Window? window;
    private nint handle;
    private Grid? root;
    private bool? localOverride;

    public CalendarReminderWindow(CalendarTextFormatter text, IReminderActions actions, ReminderWindowKind kind)
    {
        this.text = text;
        this.actions = actions;
        Kind = kind;
    }

    public ReminderWindowKind Kind { get; }

    public bool IsShowing { get; private set; }

    public IReadOnlyList<CalendarMeeting> Meetings { get; private set; } = [];

    private Localizer Strings => text.Strings;

    private double ContentWidth => Kind switch
    {
        ReminderWindowKind.HeadsUp => 420,
        ReminderWindowKind.Small => 560,
        _ => 640,
    };

    public void Show(IReadOnlyList<CalendarMeeting> meetings, DateTimeOffset now)
    {
        Meetings = meetings;
        localOverride = null;
        EnsureWindow();
        Render(now);
        Place();
        IsShowing = true;
        if (Kind == ReminderWindowKind.FullScreen)
        {
            actions.ArmEscape(true);
        }

        Log.Ui.Info($"calendar reminder shown kind={Kind} count={meetings.Count}");
    }

    /// <summary>The 15 s redraw, and the meetings a fresh read still has.</summary>
    public void Refresh(IReadOnlyList<CalendarMeeting> meetings, DateTimeOffset now)
    {
        if (!IsShowing)
        {
            return;
        }

        Meetings = meetings;
        Render(now);
        if (Kind == ReminderWindowKind.FullScreen)
        {
            // OPEN-QUESTION (spec 12 section 4.2 "follows WM_DISPLAYCHANGE"): the frame is placed again on each redraw.
            Place();
        }
    }

    public void Close()
    {
        if (!IsShowing)
        {
            return;
        }

        IsShowing = false;
        if (Kind == ReminderWindowKind.FullScreen)
        {
            actions.ArmEscape(false);
        }

        if (Kind == ReminderWindowKind.HeadsUp)
        {
            NoActivateWindow.Hide(handle);
        }
        else
        {
            window?.AppWindow.Hide();
        }

        Log.Ui.Info($"calendar reminder closed kind={Kind}");
    }

    /// <summary>Dismiss (button, Esc in the window, or the hook's Esc for the full-screen one).</summary>
    public void Dismiss()
    {
        var meetings = Meetings;
        Close();
        actions.Dismissed(Kind, meetings);
    }

    public void Dispose()
    {
        Close();
        window?.Close();
        window = null;
    }

    private void EnsureWindow()
    {
        if (window is not null)
        {
            return;
        }

        root = new Grid();
        root.KeyDown += (_, e) =>
        {
            if (e.Key == VirtualKey.Escape)
            {
                e.Handled = true;
                Dismiss();
            }
        };
        window = new Window { Content = root, Title = Strings["Reminder_UpcomingMeeting"] };
        handle = WinRT.Interop.WindowNative.GetWindowHandle(window);
        var appWindow = window.AppWindow;
        appWindow.IsShownInSwitchers = Kind == ReminderWindowKind.Small;
        if (appWindow.Presenter is OverlappedPresenter presenter)
        {
            presenter.SetBorderAndTitleBar(Kind == ReminderWindowKind.Small, Kind == ReminderWindowKind.Small);
            presenter.IsResizable = false;
            presenter.IsMaximizable = false;
            presenter.IsMinimizable = false;
            presenter.IsAlwaysOnTop = true;
        }

        appWindow.Closing += (_, e) =>
        {
            // The close box of the small window dismisses it; the window is kept for the next reminder.
            e.Cancel = true;
            Dismiss();
        };

        if (Kind == ReminderWindowKind.HeadsUp)
        {
            NoActivateWindow.Apply(handle);
            NoActivateWindow.SetRoundCorners(handle, round: true);
            appWindow.Show(false);
            // WinUI may reset extended styles on the first show (spec 04 section 9.1): set them again.
            NoActivateWindow.Apply(handle);
            NoActivateWindow.Hide(handle);
        }
    }

    private void Place()
    {
        var (x, y) = HintPlacement.CursorPosition();
        var appWindow = window!.AppWindow;
        switch (Kind)
        {
            case ReminderWindowKind.HeadsUp:
                {
                    var (work, scale) = HintPlacement.MonitorAt(x, y);
                    root!.Measure(new Windows.Foundation.Size(ContentWidth, double.PositiveInfinity));
                    var width = DockGeometry.Px(ContentWidth, scale);
                    var height = Math.Min(DockGeometry.Px(Math.Max(root.DesiredSize.Height, 200), scale), work.Bottom - work.Top);
                    var left = work.Left + ((work.Right - work.Left - width) / 2);
                    var top = work.Top + ((work.Bottom - work.Top - height) / 2);
                    var frame = new PixelRect(left, top, left + width, top + height);
                    appWindow.MoveAndResize(new RectInt32(frame.Left, frame.Top, frame.Width, frame.Height));
                    NoActivateWindow.ShowAt(handle, frame);
                    break;
                }

            case ReminderWindowKind.Small:
                {
                    var (work, scale) = HintPlacement.MonitorAt(x, y);
                    var width = DockGeometry.Px(560, scale);
                    var height = DockGeometry.Px(620, scale);
                    var left = work.Left + ((work.Right - work.Left - width) / 2);
                    var top = work.Top + Math.Max(0, (work.Bottom - work.Top - height) / 2);
                    appWindow.MoveAndResize(new RectInt32(left, top, width, height));
                    appWindow.Show(true);
                    ReminderScreen.TakeForeground(handle);
                    break;
                }

            default:
                {
                    var (bounds, _) = ReminderScreen.MonitorAt(x, y);
                    appWindow.MoveAndResize(new RectInt32(bounds.Left, bounds.Top, bounds.Width, bounds.Height));
                    if (!IsShowing)
                    {
                        appWindow.Show(true);
                        var focused = ReminderScreen.TakeForeground(handle);
                        Log.Ui.Info($"calendar reminder foreground={focused}");
                    }

                    break;
                }
        }
    }

    private void Render(DateTimeOffset now)
    {
        var grid = root!;
        grid.Children.Clear();
        grid.Background = (Brush)ThemeResources.Get(grid, Kind == ReminderWindowKind.FullScreen ? "WindowBrush" : "PanelBrush");
        grid.BorderBrush = (Brush)ThemeResources.Get(grid, "LineBrush");
        grid.BorderThickness = new Thickness(Kind == ReminderWindowKind.HeadsUp ? 1 : 0);
        if (Meetings.Count == 0)
        {
            return;
        }

        var content = BuildContent(grid, now);
        var scroller = new ScrollViewer
        {
            Content = content,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = Kind == ReminderWindowKind.FullScreen ? VerticalAlignment.Center : VerticalAlignment.Stretch,
        };
        grid.Children.Add(scroller);
        AutomationProperties.SetName(grid, Strings[Kind == ReminderWindowKind.HeadsUp ? "Reminder_UpcomingMeeting" : "Reminder_MeetingStarting"]);
        AutomationProperties.SetAutomationId(grid, "calendarReminder");
    }

    private StackPanel BuildContent(FrameworkElement theme, DateTimeOffset now)
    {
        var resources = Application.Current.Resources;
        var font = (FontFamily)resources["UiFontFamily"];
        var full = Kind != ReminderWindowKind.HeadsUp;
        var hide = actions.Preferences.HideNames;
        var meeting = Meetings[0];
        Brush Brush(string key) => (Brush)ThemeResources.Get(theme, key);
        TextBlock Line(string value, double size, string brush = "SecondaryTextBrush", bool bold = false, int maxLines = 0) => new()
        {
            Text = value,
            FontFamily = font,
            FontSize = size,
            FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal,
            TextWrapping = TextWrapping.Wrap,
            MaxLines = maxLines,
            TextTrimming = TextTrimming.CharacterEllipsis,
            Foreground = Brush(brush),
        };

        var panel = new StackPanel
        {
            Width = ContentWidth,
            Padding = new Thickness(Kind == ReminderWindowKind.HeadsUp ? 18 : 28),
            Spacing = 10,
            HorizontalAlignment = HorizontalAlignment.Center,
        };

        if (Kind == ReminderWindowKind.HeadsUp)
        {
            panel.Children.Add(Line(Strings["Reminder_UpcomingMeeting"], 12, bold: true));
        }

        // Color dot, status line, calendar.
        var header = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        header.Children.Add(new Border
        {
            Width = 9,
            Height = 9,
            CornerRadius = new CornerRadius(4.5),
            VerticalAlignment = VerticalAlignment.Center,
            Background = meeting.CalendarColorRgb is { } rgb
                ? new SolidColorBrush(ColorHelper.FromArgb(0xFF, (byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb))
                : Brush("AccentBrush"),
        });
        var status = text.Format(meeting.StatusLine(now));
        header.Children.Add(Line(meeting.CalendarTitle is { Length: > 0 } calendar ? $"{status} · {calendar}" : status, 12.5, "AccentTextBrush", bold: true));
        panel.Children.Add(header);

        var title = Line(hide ? Strings["Reminder_Meeting"] : meeting.Title, Kind switch
        {
            ReminderWindowKind.HeadsUp => 19,
            ReminderWindowKind.Small => 22,
            _ => 34,
        }, "TextBrush", bold: true, maxLines: 3);
        AutomationProperties.SetHeadingLevel(title, Microsoft.UI.Xaml.Automation.Peers.AutomationHeadingLevel.Level1);
        panel.Children.Add(title);
        panel.Children.Add(Line(text.Schedule(meeting), 13));
        if (!string.IsNullOrWhiteSpace(meeting.Location) && !hide)
        {
            panel.Children.Add(Line(meeting.Location.Trim(), 13, maxLines: 2));
        }

        if (!hide && meeting.Attendees is { Count: > 0 } attendees)
        {
            panel.Children.Add(Line(Strings["Reminder_PeopleTitle"], 12, "TextBrush", bold: true));
            panel.Children.Add(Line(text.AttendeeSummary(attendees), 12.5));
            if (full)
            {
                if (meeting.Organizer() is { } organizer)
                {
                    panel.Children.Add(Line(string.Format(System.Globalization.CultureInfo.CurrentCulture, Strings["Reminder_OrganizedBy"], text.Name(organizer)), 12.5));
                }

                panel.Children.Add(People(attendees, font, Brush));
            }
        }

        if (!hide && TrayCalendarBlock.AgendaLines(meeting.Notes) is { Count: > 0 } agenda)
        {
            panel.Children.Add(Line(Strings["Reminder_Agenda"], 12, "TextBrush", bold: true));
            panel.Children.Add(Line(string.Join("\n", full ? agenda : agenda.Take(2)), 12.5, maxLines: full ? 0 : 2));
        }

        if (Meetings.Count > 1)
        {
            panel.Children.Add(Line(Strings["Reminder_AlsoStarting"], 12, "TextBrush", bold: true));
            foreach (var other in Meetings.Skip(1))
            {
                panel.Children.Add(Line($"{(hide ? Strings["Reminder_Meeting"] : other.Title)} · {text.Format(other.StatusLine(now))}", 12.5, maxLines: 1));
            }
        }

        panel.Children.Add(Buttons(meeting, font));
        if (actions.Preferences.RecordOnJoin || meeting.MeetingUrl is null)
        {
            panel.Children.Add(Line(Strings[ProcessingKey()], 12));
        }

        panel.Children.Add(Footer(font));
        return panel;
    }

    private Grid People(IReadOnlyList<CalendarAttendee> attendees, FontFamily font, Func<string, Brush> brush)
    {
        var grid = new Grid { ColumnSpacing = 16, RowSpacing = 6 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var shown = attendees.Take(MaxPeople).ToList();
        for (var i = 0; i < shown.Count; i++)
        {
            if (i % 2 == 0)
            {
                grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            }

            var person = shown[i];
            var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
            var icon = new FontIcon
            {
                FontFamily = (FontFamily)Application.Current.Resources["IconFontFamily"],
                Glyph = person.Response switch
                {
                    CalendarResponse.Accepted => "",
                    CalendarResponse.Declined => "",
                    CalendarResponse.Tentative => "",
                    _ => "",
                },
                FontSize = 12,
                Foreground = brush("SecondaryTextBrush"),
            };
            AutomationProperties.SetName(icon, Strings[person.Response switch
            {
                CalendarResponse.Accepted => "Reminder_ResponseAccepted",
                CalendarResponse.Declined => "Reminder_ResponseDeclined",
                CalendarResponse.Tentative => "Reminder_ResponseMaybe",
                _ => "Reminder_ResponseNone",
            }]);
            row.Children.Add(icon);
            var name = text.Name(person) + (person.IsCurrentUser ? " " + Strings["Reminder_You"] : string.Empty);
            var texts = new StackPanel();
            texts.Children.Add(new TextBlock { Text = name, FontFamily = font, FontSize = 12.5, TextTrimming = TextTrimming.CharacterEllipsis, Foreground = brush("TextBrush") });
            if (!string.IsNullOrWhiteSpace(person.Email) && person.Email != name)
            {
                texts.Children.Add(new TextBlock { Text = person.Email, FontFamily = font, FontSize = 11, TextTrimming = TextTrimming.CharacterEllipsis, Foreground = brush("SecondaryTextBrush") });
            }

            row.Children.Add(texts);
            Grid.SetRow(row, i / 2);
            Grid.SetColumn(row, i % 2);
            grid.Children.Add(row);
        }

        if (attendees.Count > MaxPeople)
        {
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var more = new TextBlock
            {
                Text = string.Format(System.Globalization.CultureInfo.CurrentCulture, Strings["Reminder_AndMore"], attendees.Count - MaxPeople),
                FontFamily = font,
                FontSize = 12,
                Foreground = brush("SecondaryTextBrush"),
            };
            Grid.SetRow(more, grid.RowDefinitions.Count - 1);
            grid.Children.Add(more);
        }

        return grid;
    }

    /// <summary>Join / Join and record / Copy link, or Record meeting; the start reminder adds Change. Primary left.</summary>
    private StackPanel Buttons(CalendarMeeting meeting, FontFamily font)
    {
        var resources = Application.Current.Resources;
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Margin = new Thickness(0, 6, 0, 0) };
        Button Make(string key, string id, bool primary, Action click)
        {
            var button = new Button { Content = Strings[key], MinHeight = 32, FontFamily = font };
            if (primary)
            {
                button.Style = (Style)resources["BrandAccentButtonStyle"];
            }

            AutomationProperties.SetAutomationId(button, id);
            button.Click += (_, _) => click();
            row.Children.Add(button);
            return button;
        }

        var prefs = actions.Preferences;
        if (meeting.MeetingUrl is not null)
        {
            Make("Reminder_Join", "calendarReminder.join", true, () => Act(() => actions.Join(meeting, prefs.RecordOnJoin, localOverride)));
            if (!prefs.RecordOnJoin)
            {
                Make("Reminder_JoinAndRecord", "calendarReminder.joinAndRecord", false, () => Act(() => actions.Join(meeting, true, localOverride)));
            }

            Make("Reminder_CopyLink", "calendarReminder.copyLink", false, () => actions.CopyLink(meeting));
        }
        else
        {
            Make("Reminder_RecordMeeting", "calendarReminder.record", true, () => Act(() => actions.Join(meeting, true, localOverride)));
        }

        if (Kind != ReminderWindowKind.HeadsUp && (prefs.RecordOnJoin || meeting.MeetingUrl is null))
        {
            row.Children.Add(ChangeButton(font));
        }

        return row;
    }

    /// <summary>"Change": this PC or the cloud for this meeting only (Mac RunTimeRouting.calendarSegment).</summary>
    private DropDownButton ChangeButton(FontFamily font)
    {
        var menu = new MenuFlyout();
        var local = new ToggleMenuFlyoutItem { Text = Strings["Reminder_OnThisPc"], IsChecked = Segment() == MeetingSegment.ThisPc };
        local.Click += (_, _) => SetOverride(true);
        var cloud = new ToggleMenuFlyoutItem { Text = Strings["Reminder_LiveInCloud"], IsChecked = Segment() == MeetingSegment.Cloud, IsEnabled = actions.CloudPossible };
        cloud.Click += (_, _) => SetOverride(false);
        menu.Items.Add(local);
        menu.Items.Add(cloud);
        menu.Items.Add(new MenuFlyoutSeparator());
        menu.Items.Add(new MenuFlyoutItem { Text = Strings["Reminder_AppliesToThisMeeting"], IsEnabled = false });
        if (!actions.LocalReady)
        {
            var download = new MenuFlyoutItem { Text = Strings["Reminder_DownloadModel"] };
            download.Click += (_, _) => actions.DownloadModel();
            menu.Items.Add(download);
        }

        var button = new DropDownButton { Content = Strings["Reminder_Change"], Flyout = menu, MinHeight = 32, FontFamily = font };
        AutomationProperties.SetAutomationId(button, "calendarReminder.change");
        return button;
    }

    private void SetOverride(bool local)
    {
        localOverride = local;
        Render(DateTimeOffset.Now);
    }

    private MeetingSegment Segment()
    {
        var defaults = actions.MeetingDefaults;
        return CalendarMeetingRoute.Segment(localOverride, defaults.StartsIn, CalendarMeetingRoute.ShowsThisPc(defaults));
    }

    /// <summary>Port of: CalendarReminderView.processingLine.</summary>
    private string ProcessingKey() => Segment() switch
    {
        MeetingSegment.Cloud => "Reminder_ProcessingCloud",
        MeetingSegment.ThisPc when actions.LocalReady => "Reminder_ProcessingLocal",
        _ => "Reminder_ProcessingRecordOnly",
    };

    /// <summary>Snooze (1 / 5 minutes) and Dismiss for the start reminder; Dismiss only for the heads-up.</summary>
    private Grid Footer(FontFamily font)
    {
        var footer = new Grid { Margin = new Thickness(0, 10, 0, 0), ColumnSpacing = 8 };
        footer.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        footer.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var column = 0;
        if (Kind != ReminderWindowKind.HeadsUp)
        {
            var menu = new MenuFlyout();
            foreach (var (minutes, key) in new[] { (1, "Reminder_Snooze1"), (5, "Reminder_Snooze5") })
            {
                var item = new MenuFlyoutItem { Text = Strings[key] };
                item.Click += (_, _) =>
                {
                    var meetings = Meetings;
                    Close();
                    actions.Snooze(meetings, minutes);
                };
                menu.Items.Add(item);
            }

            var snooze = new DropDownButton { Content = Strings["Reminder_Snooze"], Flyout = menu, MinHeight = 32, FontFamily = font };
            AutomationProperties.SetAutomationId(snooze, "calendarReminder.snooze");
            footer.Children.Add(snooze);
            column = 1;
        }

        var dismiss = new Button
        {
            Content = Kind == ReminderWindowKind.HeadsUp ? Strings["Reminder_Dismiss"] : Strings["Reminder_DismissEsc"],
            MinHeight = 32,
            FontFamily = font,
            HorizontalAlignment = HorizontalAlignment.Right,
        };
        AutomationProperties.SetAutomationId(dismiss, "calendarReminder.dismiss");
        dismiss.Click += (_, _) => Dismiss();
        Grid.SetColumn(dismiss, column);
        if (column == 0)
        {
            Grid.SetColumnSpan(dismiss, 2);
        }

        footer.Children.Add(dismiss);
        return footer;
    }

    /// <summary>Join closes the window first: the join may open a browser or the meeting app.</summary>
    private void Act(Action action)
    {
        Close();
        action();
    }
}
