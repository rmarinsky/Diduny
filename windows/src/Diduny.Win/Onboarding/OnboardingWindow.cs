using System.Runtime.InteropServices;
using Microsoft.UI;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Windows.UI;

namespace Diduny.Win.Onboarding;

/// <summary>
/// The setup guide window (spec 05 section 4.2): 1040 x 700 epx, min 900 x 650, max 1600 x 1100, centred, title
/// "Welcome to Diduny", caption buttons on the right. Close = "Set up later".
/// </summary>
// OPEN-QUESTION Q13: the theme follows Windows (OPEN-QUESTIONS proposed default), not the Mac's always-dark window.
public sealed partial class OnboardingWindow : Window
{
    private const int DefaultWidth = 1040;
    private const int DefaultHeight = 700;
    private readonly OnboardingView view;
    private bool finished;

    public OnboardingWindow(string title, OnboardingView view)
    {
        this.view = view;
        Content = view;
        Title = title;
        ExtendsContentIntoTitleBar = true;
        SetTitleBar(view.DragRegion);
        AppWindow.SetIcon(Path.Combine(AppContext.BaseDirectory, "Assets", "Diduny.ico"));

        var scale = GetDpiForWindow(WinRT.Interop.WindowNative.GetWindowHandle(this)) / 96.0;
        if (AppWindow.Presenter is OverlappedPresenter presenter)
        {
            presenter.PreferredMinimumWidth = (int)Math.Round(900 * scale);
            presenter.PreferredMinimumHeight = (int)Math.Round(650 * scale);
            presenter.PreferredMaximumWidth = (int)Math.Round(1600 * scale);
            presenter.PreferredMaximumHeight = (int)Math.Round(1100 * scale);
        }

        var area = DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Primary).WorkArea;
        var w = (int)Math.Round(DefaultWidth * scale);
        var h = (int)Math.Round(DefaultHeight * scale);
        AppWindow.MoveAndResize(new Windows.Graphics.RectInt32(area.X + ((area.Width - w) / 2), area.Y + ((area.Height - h) / 2), w, h));

        view.ActualThemeChanged += (_, _) => ApplyCaptionColors();
        ApplyCaptionColors();
        view.Finished += () => Finish(closeWindow: true);
        Activated += (_, e) =>
        {
            if (e.WindowActivationState != WindowActivationState.Deactivated)
            {
                view.Refresh();
            }
        };
        Closed += (_, _) => Finish(closeWindow: false);
    }

    /// <summary>Raised once: "Set up later", Close or "Open Diduny".</summary>
    public event Action? Finished;

    private void Finish(bool closeWindow)
    {
        if (finished)
        {
            return;
        }

        finished = true;
        view.Detach();
        Finished?.Invoke();
        if (closeWindow)
        {
            Close();
        }
    }

    /// <summary>The same caption colours as the main window.</summary>
    private void ApplyCaptionColors()
    {
        var dark = view.ActualTheme == ElementTheme.Dark;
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

    [LibraryImport("user32.dll")]
    private static partial uint GetDpiForWindow(nint hwnd);
}
