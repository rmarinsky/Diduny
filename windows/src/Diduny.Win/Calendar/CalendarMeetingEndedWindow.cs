using System.Globalization;
using Diduny.Win.Core.Logging;
using Diduny.Win.EdgePanel;
using Diduny.Win.Native.Overlay;
using Diduny.Win.Services;
using Microsoft.UI.Text;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.Graphics;
using Windows.System;

namespace Diduny.Win.Calendar;

// Port of: MeetingEndedView and CalendarReminderController.showMeetingEnded (Diduny/Features/Calendar/CalendarReminderController.swift).
/// <summary>
/// "%@ has ended" (spec 12 sections 4.2, 4.5): a 380 epx card, top-right of the primary monitor's work area with a
/// 20 epx inset, that never activates. Keep recording (Esc after a click) closes it; Stop recording stops the meeting.
/// The same frame as the P6 call-ended offer (<c>CallEndedWindow</c>). UI thread only.
/// </summary>
internal sealed class CalendarMeetingEndedWindow(Localizer strings) : IDisposable
{
    private const double Width = 380;
    private const double Margin = 20;

    private Window? window;
    private nint handle;
    private Grid? root;
    private TextBlock? title;
    private Action? stop;

    public bool IsShowing { get; private set; }

    public void Show(string meetingTitle, Action stopRecording)
    {
        EnsureWindow();
        stop = stopRecording;
        title!.Text = string.Format(CultureInfo.CurrentCulture, strings["Reminder_MeetingEnded"], meetingTitle);

        // The primary monitor: the point (0, 0) is on it.
        var (work, scale) = HintPlacement.MonitorAt(0, 0);
        root!.Measure(new Windows.Foundation.Size(Width, double.PositiveInfinity));
        var width = DockGeometry.Px(Width, scale);
        var height = DockGeometry.Px(Math.Max(root.DesiredSize.Height, 130), scale);
        var margin = DockGeometry.Px(Margin, scale);
        var frame = new PixelRect(work.Right - width - margin, work.Top + margin, work.Right - margin, work.Top + margin + height);
        window!.AppWindow.MoveAndResize(new RectInt32(frame.Left, frame.Top, frame.Width, frame.Height));
        NoActivateWindow.ShowAt(handle, frame);
        IsShowing = true;
        Log.Ui.Info($"calendar meeting ended prompt shown");
    }

    public void Close()
    {
        if (!IsShowing)
        {
            return;
        }

        IsShowing = false;
        stop = null;
        NoActivateWindow.Hide(handle);
    }

    public void Dispose()
    {
        window?.Close();
        window = null;
    }

    private void EnsureWindow()
    {
        if (window is not null)
        {
            return;
        }

        root = BuildContent();
        window = new Window { Content = root, Title = "Diduny" };
        handle = WinRT.Interop.WindowNative.GetWindowHandle(window);
        var appWindow = window.AppWindow;
        appWindow.IsShownInSwitchers = false;
        if (appWindow.Presenter is OverlappedPresenter presenter)
        {
            presenter.SetBorderAndTitleBar(false, false);
            presenter.IsResizable = false;
            presenter.IsMaximizable = false;
            presenter.IsMinimizable = false;
            presenter.IsAlwaysOnTop = true;
        }

        NoActivateWindow.Apply(handle);
        NoActivateWindow.SetRoundCorners(handle, round: true);
        appWindow.Show(false);
        NoActivateWindow.Apply(handle);
        NoActivateWindow.Hide(handle);
    }

    private Grid BuildContent()
    {
        var resources = Application.Current.Resources;
        var font = (FontFamily)resources["UiFontFamily"];
        var grid = new Grid { Width = Width, Padding = new Thickness(16), RowSpacing = 12, BorderThickness = new Thickness(1) };
        grid.Background = (Brush)ThemeResources.Get(grid, "PanelBrush");
        grid.BorderBrush = (Brush)ThemeResources.Get(grid, "LineBrush");
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        AutomationProperties.SetAutomationId(grid, "calendarMeetingEnded");

        var texts = new StackPanel { Spacing = 5 };
        title = new TextBlock
        {
            FontFamily = font,
            FontSize = 15,
            FontWeight = FontWeights.SemiBold,
            TextWrapping = TextWrapping.Wrap,
            MaxLines = 2,
            Foreground = (Brush)ThemeResources.Get(grid, "TextBrush"),
        };
        AutomationProperties.SetLiveSetting(title, Microsoft.UI.Xaml.Automation.Peers.AutomationLiveSetting.Polite);
        texts.Children.Add(title);
        texts.Children.Add(new TextBlock
        {
            Text = strings["Reminder_StillRecording"],
            FontFamily = font,
            FontSize = 12.5,
            TextWrapping = TextWrapping.Wrap,
            Foreground = (Brush)ThemeResources.Get(grid, "SecondaryTextBrush"),
        });
        grid.Children.Add(texts);

        var buttons = new Grid { ColumnSpacing = 8 };
        Grid.SetRow(buttons, 1);
        buttons.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        buttons.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var keep = new Button { Content = strings["Prompt_KeepRecording"], HorizontalAlignment = HorizontalAlignment.Stretch, MinHeight = 32, FontFamily = font };
        AutomationProperties.SetAutomationId(keep, "calendarMeetingEnded.keep");
        keep.Click += (_, _) => Close();
        var stopButton = new Button
        {
            Content = strings["Prompt_StopRecording"],
            HorizontalAlignment = HorizontalAlignment.Stretch,
            MinHeight = 32,
            FontFamily = font,
            Style = (Style)resources["BrandAccentButtonStyle"],
        };
        AutomationProperties.SetAutomationId(stopButton, "calendarMeetingEnded.stop");
        Grid.SetColumn(stopButton, 1);
        stopButton.Click += (_, _) =>
        {
            var action = stop;
            Close();
            action?.Invoke();
        };
        buttons.Children.Add(keep);
        buttons.Children.Add(stopButton);
        grid.Children.Add(buttons);
        grid.KeyDown += (_, e) =>
        {
            if (e.Key == VirtualKey.Escape)
            {
                e.Handled = true;
                Close();
            }
        };
        return grid;
    }
}
