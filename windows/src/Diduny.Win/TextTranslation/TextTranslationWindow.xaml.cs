using System.Runtime.InteropServices;
using Diduny.Win.Core.TextTranslation;
using Diduny.Win.Services;
using Microsoft.UI;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Windows.System;
using Windows.UI;

namespace Diduny.Win.TextTranslation;

// Port of: TextTranslationWindowController (Diduny/Features/TextTranslation/TextTranslationWindowController.swift)
/// <summary>
/// The Translate window (Ctrl+Alt+T, spec 02 section 1.D): 540 x 450 content, centred, always on top, only the close
/// caption button (right). Esc and close hide it; Ctrl+Enter translates. No logic: it binds to the view model.
/// </summary>
public sealed partial class TextTranslationWindow : Window
{
    private const int ContentWidth = 540;
    private const int ContentHeight = 450;

    public TextTranslationWindow(TextTranslationViewModel viewModel, Localizer strings)
    {
        ViewModel = viewModel;
        InitializeComponent();
        Title = strings["TranslateWindow_Title"];
        TitleText.Text = strings["TranslateWindow_Title"];
        FromLabel.Text = strings["TranslateWindow_From"];
        ToLabel.Text = strings["TranslateWindow_To"];
        TranslateButton.Content = strings["TranslateWindow_Translate"];
        ToolTipService.SetToolTip(TranslateButton, strings["TranslateWindow_TranslateShortcut"]);
        ToolTipService.SetToolTip(SwapButton, strings["TranslateWindow_Swap"]);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(SwapButton, strings["TranslateWindow_Swap"]);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(SourcePicker, strings["TranslateWindow_From"]);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(TargetPicker, strings["TranslateWindow_To"]);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(SourceBox, strings["TranslateWindow_Source"]);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(TranslationBox, strings["TranslateWindow_Translation"]);
        SourceLabel.Text = strings["TranslateWindow_Source"];
        TranslationLabel.Text = strings["TranslateWindow_Translation"];
        CopiedText.Text = strings["TranslateWindow_Copied"];
        CopyText.Text = strings["TranslateWindow_Copy"];

        ExtendsContentIntoTitleBar = true;
        SetTitleBar(TitleBar);
        AppWindow.SetIcon(Path.Combine(AppContext.BaseDirectory, "Assets", "Diduny.ico"));
        if (AppWindow.Presenter is OverlappedPresenter presenter)
        {
            presenter.IsAlwaysOnTop = true;
            presenter.IsResizable = false;
            presenter.IsMaximizable = false;
            presenter.IsMinimizable = false;
        }

        var bar = AppWindow.TitleBar;
        bar.ButtonBackgroundColor = Colors.Transparent;
        bar.ButtonInactiveBackgroundColor = Colors.Transparent;
        bar.ButtonForegroundColor = Color.FromArgb(255, 245, 245, 247);
        bar.ButtonInactiveForegroundColor = Color.FromArgb(255, 166, 166, 173);
        // The Mac shows no focus ring until Tab: on each activation the source text takes the focus (not the first
        // picker with a keyboard focus ring).
        Activated += (_, args) =>
        {
            if (args.WindowActivationState != WindowActivationState.Deactivated)
            {
                // On the first show the content loads after the activation: focus it once the layout ran.
                DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () => SourceBox.Focus(FocusState.Programmatic));
            }
        };
        AppWindow.Closing += (sender, args) =>
        {
            args.Cancel = true;
            Hide();
        };
    }

    public TextTranslationViewModel ViewModel { get; }

    public bool IsShown => AppWindow.IsVisible;

    /// <summary>Shows the window centred on the display of the mouse (first show) and activates it. With the content in
    /// the title bar, Windows adds the 32 epx bar to the 540 x 450 client.</summary>
    public void ShowAndActivate()
    {
        if (!AppWindow.IsVisible)
        {
            var scale = GetDpiForWindow(WinRT.Interop.WindowNative.GetWindowHandle(this)) / 96.0;
            AppWindow.ResizeClient(new Windows.Graphics.SizeInt32(
                (int)Math.Round(ContentWidth * scale),
                (int)Math.Round(ContentHeight * scale)));
            var size = AppWindow.Size;
            var area = DisplayArea.GetFromPoint(CursorPoint(), DisplayAreaFallback.Primary).WorkArea;
            AppWindow.Move(new Windows.Graphics.PointInt32(area.X + ((area.Width - size.Width) / 2), area.Y + ((area.Height - size.Height) / 2)));
        }

        AppWindow.Show(true);
        Activate();
        SetForegroundWindow(WinRT.Interop.WindowNative.GetWindowHandle(this));
    }

    public void Hide()
    {
        ViewModel.Cancel();
        AppWindow.Hide();
    }

    private void OnPreviewKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == VirtualKey.Escape)
        {
            e.Handled = true;
            Hide();
        }
        else if (e.Key == VirtualKey.Enter && IsControlDown())
        {
            e.Handled = true;
            if (ViewModel.CanTranslate)
            {
                ViewModel.Translate();
            }
        }
    }

    private static Windows.Graphics.PointInt32 CursorPoint()
    {
        var (x, y) = Native.Overlay.HintPlacement.CursorPosition();
        return new Windows.Graphics.PointInt32(x, y);
    }

    private static bool IsControlDown() =>
        Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Control).HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down);

    private void OnTranslateClick(object sender, RoutedEventArgs e) => ViewModel.Translate();

    private void OnSwapClick(object sender, RoutedEventArgs e) => ViewModel.SwapLanguagesAndText();

    private void OnCopyClick(object sender, RoutedEventArgs e) => ViewModel.CopyTranslation();

    [LibraryImport("user32.dll")]
    private static partial uint GetDpiForWindow(nint hwnd);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetForegroundWindow(nint hwnd);
}
