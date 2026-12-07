using Diduny.Win.Core.Logging;
using Diduny.Win.Core.Meetings.Detection;
using Diduny.Win.EdgePanel;
using Diduny.Win.Native.Overlay;
using Diduny.Win.Services;
using Microsoft.UI.Text;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.Graphics;
using Windows.System;

namespace Diduny.Win.Meetings;

// Port of: MeetingEndedView and CalendarReminderController.showMeetingEnded / closeMeetingEnded
// (Diduny/Features/Calendar/CalendarReminderController.swift:120-152, 351+). P6 S3, spec 11 section 7.5.
/// <summary>
/// "Looks like the call ended": a small topmost panel, 380 wide, top-right of the work area of the monitor under the
/// pointer with a 20 px margin, that never activates (OPEN-QUESTION Q44: not a toast). Keep recording (Esc after a
/// click) closes it; Stop recording runs the stop. One at a time: a new one replaces the old. UI thread only.
/// Button order: the Mac order (Keep left, Stop right, primary), as the prompt keeps its screenshot order (spec 11 7.4).
/// </summary>
internal sealed class CallEndedWindow : ICallEndedOffer, IDisposable
{
    private const double Width = 380;
    private const double Margin = 20;

    private readonly Localizer strings;
    private Window? window;
    private nint handle;
    private Grid? root;
    private TextBlock? message;
    private Action? stop;

    public CallEndedWindow(Localizer strings) => this.strings = strings;

    public bool IsShowing { get; private set; }

    public void Show(string clientName, Action stopRecording)
    {
        Close();
        EnsureWindow();
        stop = stopRecording;
        message!.Text = strings.Format("Prompt_CallEndedMessage", clientName);

        var (x, y) = HintPlacement.CursorPosition();
        var (work, scale) = HintPlacement.MonitorAt(x, y);
        root!.Measure(new Windows.Foundation.Size(Width, double.PositiveInfinity));
        var width = DockGeometry.Px(Width, scale);
        var height = DockGeometry.Px(Math.Max(root.DesiredSize.Height, 160), scale);
        var margin = DockGeometry.Px(Margin, scale);
        var frame = new PixelRect(work.Right - width - margin, work.Top + margin, work.Right - margin, work.Top + margin + height);
        window!.AppWindow.MoveAndResize(new RectInt32(frame.Left, frame.Top, frame.Width, frame.Height));
        NoActivateWindow.ShowAt(handle, frame);
        IsShowing = true;
        Log.Ui.Info($"call ended offer shown");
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
        Log.Ui.Info($"call ended offer closed");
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
        // WinUI may reset extended styles on the first show (spec 04 section 9.1): set them again.
        NoActivateWindow.Apply(handle);
        NoActivateWindow.Hide(handle);
    }

    private Grid BuildContent()
    {
        var resources = Application.Current.Resources;
        var grid = new Grid
        {
            Width = Width,
            Padding = new Thickness(16),
            RowSpacing = 14,
            BorderThickness = new Thickness(1),
        };
        var font = (FontFamily)resources["UiFontFamily"];
        grid.Background = (Brush)ThemeResources.Get(grid, "PanelBrush");
        grid.BorderBrush = (Brush)ThemeResources.Get(grid, "LineBrush");
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        AutomationProperties.SetName(grid, strings["Prompt_CallEndedTitle"]);
        AutomationProperties.SetAutomationId(grid, "callEnded");

        var top = new Grid { ColumnSpacing = 12 };
        top.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        top.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var tile = new Border
        {
            Width = 44,
            Height = 44,
            CornerRadius = new CornerRadius(11),
            VerticalAlignment = VerticalAlignment.Top,
            Background = (Brush)ThemeResources.Get(grid, "TintBrush"),
            Child = new FontIcon
            {
                FontFamily = (FontFamily)resources["IconFontFamily"],
                Glyph = char.ConvertFromUtf32(0xE71A), // Stop (SF "stop.circle").
                FontSize = 20,
                Foreground = (Brush)ThemeResources.Get(grid, "AccentTextBrush"),
            },
        };
        AutomationProperties.SetAccessibilityView(tile, Microsoft.UI.Xaml.Automation.Peers.AccessibilityView.Raw);
        top.Children.Add(tile);
        var texts = new StackPanel { Spacing = 5 };
        Grid.SetColumn(texts, 1);
        texts.Children.Add(new TextBlock
        {
            Text = strings["Prompt_CallEndedTitle"],
            FontFamily = font,
            FontSize = 15,
            FontWeight = FontWeights.SemiBold,
            TextWrapping = TextWrapping.Wrap,
            MaxLines = 2,
            Foreground = (Brush)ThemeResources.Get(grid, "TextBrush"),
        });
        message = new TextBlock
        {
            FontFamily = font,
            FontSize = 12.5,
            TextWrapping = TextWrapping.Wrap,
            Foreground = (Brush)ThemeResources.Get(grid, "SecondaryTextBrush"),
        };
        AutomationProperties.SetLiveSetting(message, Microsoft.UI.Xaml.Automation.Peers.AutomationLiveSetting.Polite);
        texts.Children.Add(message);
        top.Children.Add(texts);
        grid.Children.Add(top);

        var buttons = new Grid { ColumnSpacing = 8 };
        Grid.SetRow(buttons, 1);
        buttons.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        buttons.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var keep = new Button { Content = strings["Prompt_KeepRecording"], HorizontalAlignment = HorizontalAlignment.Stretch, MinHeight = 32, FontFamily = font };
        AutomationProperties.SetAutomationId(keep, "callEnded.keep");
        keep.Click += (_, _) => Close();
        var stopButton = new Button
        {
            Content = strings["Prompt_StopRecording"],
            HorizontalAlignment = HorizontalAlignment.Stretch,
            MinHeight = 32,
            FontFamily = font,
            Style = (Style)resources["BrandAccentButtonStyle"],
        };
        AutomationProperties.SetAutomationId(stopButton, "callEnded.stop");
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

        // Esc = Keep recording, once the person clicked into the panel (Mac .cancelAction).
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
