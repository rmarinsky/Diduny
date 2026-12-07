using Diduny.Win.Core.Logging;
using Diduny.Win.Native.Overlay;
using Microsoft.UI;
using Microsoft.UI.Composition.SystemBackdrops;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Windows.Graphics;
using Windows.UI.ViewManagement;
using WinRT;

namespace Diduny.Win.EdgePanel;

/// <summary>
/// The expanded edge panel window (spec 04 section 9.1): a WinUI window without caption or border, topmost, not in
/// Alt+Tab or the taskbar, that never activates (<see cref="NoActivateWindow"/>). Acrylic backdrop with the
/// <c>panel</c> tint (9.2); a solid <c>panel</c> fill when transparency effects are off, in high contrast, or where
/// acrylic is not supported (Windows 10). The size changes in one step; motion runs inside (8.3).
/// OPEN-QUESTION (spec 04 Q2): the tab stays its own layered window (P0 <see cref="EdgeTabWindow"/>); this window holds
/// home, live and outcome.
/// </summary>
internal sealed class EdgePanelWindow : IDisposable
{
    private readonly Window window;
    private readonly AppWindow appWindow;
    private readonly UISettings uiSettings = new();
    private readonly AccessibilitySettings accessibility = new();
    private DesktopAcrylicController? acrylic;
    private SystemBackdropConfiguration? backdropConfig;
    private bool shown;

    public EdgePanelWindow(EdgePanelView view)
    {
        View = view;
        window = new Window { Content = view, Title = "Diduny" };
        Handle = WinRT.Interop.WindowNative.GetWindowHandle(window);
        appWindow = window.AppWindow;
        appWindow.IsShownInSwitchers = false;
        if (appWindow.Presenter is OverlappedPresenter presenter)
        {
            presenter.SetBorderAndTitleBar(false, false);
            presenter.IsResizable = false;
            presenter.IsMaximizable = false;
            presenter.IsMinimizable = false;
            presenter.IsAlwaysOnTop = true;
        }

        NoActivateWindow.Apply(Handle);
        NoActivateWindow.SetRoundCorners(Handle, round: true);
        view.ActualThemeChanged += (_, _) => UpdateBackdrop();
        UpdateBackdrop();
    }

    public EdgePanelView View { get; }

    public nint Handle { get; }

    public bool IsShown => shown;

    /// <summary>Places the window at <paramref name="frame"/> (physical pixels) and shows it without activation.</summary>
    public void ShowAt(PixelRect frame)
    {
        appWindow.MoveAndResize(new RectInt32(frame.Left, frame.Top, frame.Width, frame.Height));
        if (!shown)
        {
            appWindow.Show(false);
            // WinUI may reset extended styles on the first show (spec 04 section 9.1): set them again.
            NoActivateWindow.Apply(Handle);
            shown = true;
        }

        NoActivateWindow.ShowAt(Handle, frame);
    }

    public void Hide()
    {
        if (!shown)
        {
            return;
        }

        NoActivateWindow.Hide(Handle);
        shown = false;
    }

    /// <summary>The window rectangle, physical pixels.</summary>
    public PixelRect Frame => NoActivateWindow.Frame(Handle);

    /// <summary>A header drag: moves the window without a size change or activation.</summary>
    public void MoveTo(int left, int top) => NoActivateWindow.MoveTo(Handle, left, top);

    public bool ContainsCursor() => shown && NoActivateWindow.ContainsCursor(Handle);

    /// <summary>Transparency effects and high contrast can change while the panel is open.</summary>
    public void UpdateBackdrop()
    {
        var wantAcrylic = DesktopAcrylicController.IsSupported() && uiSettings.AdvancedEffectsEnabled && !accessibility.HighContrast;
        var surface = View.Surface;
        if (!wantAcrylic)
        {
            DisposeAcrylic();
            surface.Background = (Brush)ThemeResources.Get(View, "PanelBrush");
            return;
        }

        var panel = ((Microsoft.UI.Xaml.Media.SolidColorBrush)ThemeResources.Get(View, "PanelBrush")).Color;
        if (acrylic is null)
        {
            backdropConfig = new SystemBackdropConfiguration { IsInputActive = true };
            acrylic = new DesktopAcrylicController();
            acrylic.AddSystemBackdropTarget(window.As<Microsoft.UI.Composition.ICompositionSupportsSystemBackdrop>());
            acrylic.SetSystemBackdropConfiguration(backdropConfig);
            Log.Ui.Debug($"edge panel backdrop acrylic");
        }

        // The panel never activates, so the backdrop stays in its active look (IsInputActive) instead of the fallback.
        // Tint and luminosity: spec 04 section 9.2 [unverified values].
        backdropConfig!.Theme = View.ActualTheme == ElementTheme.Dark ? SystemBackdropTheme.Dark : SystemBackdropTheme.Light;
        acrylic.TintColor = panel;
        acrylic.TintOpacity = 0.85f;
        acrylic.LuminosityOpacity = 0.9f;
        acrylic.FallbackColor = panel;
        surface.Background = new Microsoft.UI.Xaml.Media.SolidColorBrush(Colors.Transparent);
    }

    public void Dispose()
    {
        DisposeAcrylic();
        window.Close();
    }

    private void DisposeAcrylic()
    {
        acrylic?.Dispose();
        acrylic = null;
        backdropConfig = null;
    }
}
