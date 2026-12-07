using Diduny.Win.Core.PasteMark;
using Diduny.Win.Native.Overlay;
using Diduny.Win.Services;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Windows.Foundation;
using Windows.Graphics;
using Windows.UI.ViewManagement;

namespace Diduny.Win.Hints;

// Port of: TypingHintPanel and TypingHintPlacement (Diduny/Features/TypingHints/TypingHintPanel.swift)
/// <summary>
/// One floating hint window (toast, chip or proposal, spec 13 section 7): topmost, never takes focus, hidden from the
/// switchers; click-through when the hint takes no clicks. Show and Hide run on the UI thread;
/// <see cref="IsVisible"/> and <see cref="ContainsMouse"/> may be read from any thread.
/// </summary>
internal sealed class TypingHintSurface : IDisposable
{
    /// <summary>Fade-out (Mac TypingHintPanel.fadeOut).</summary>
    public static readonly TimeSpan FadeOut = TimeSpan.FromSeconds(0.15);

    private readonly Localizer strings;
    private readonly UISettings uiSettings = new();
    private Window? window;
    private Grid? root;
    private volatile nint handle;
    private volatile bool visible;
    private int generation;

    public TypingHintSurface(Localizer strings, string name)
    {
        this.strings = strings;
        Name = name;
    }

    public string Name { get; }

    /// <summary>On screen and not fading out.</summary>
    public bool IsVisible => visible;

    /// <summary>The pointer is inside the window (any thread).</summary>
    public bool ContainsMouse => visible && handle != 0 && NoActivateWindow.ContainsCursor(handle);

    /// <summary>Shows <paramref name="content"/> at <paramref name="point"/> (physical px), or right of
    /// <paramref name="caret"/> for the logo hints.</summary>
    public void Show(TypingHintContent content, (int X, int Y) point, CaretRect? caret)
    {
        generation++;
        EnsureWindow();
        var reduceMotion = !uiSettings.AnimationsEnabled;
        var (view, onShown) = TypingHintViews.Build(content, strings, reduceMotion);
        root!.Children.Clear();
        root.Children.Add(view);
        root.Opacity = 1;

        var anchorX = caret is { } c ? (int)c.Right : point.X;
        var anchorY = caret is { } c2 ? (int)c2.MidY : point.Y;
        var (work, scale) = HintPlacement.MonitorAt(anchorX, anchorY);
        var (minWidth, maxWidth) = content.WidthRange;
        maxWidth = Math.Max(minWidth, Math.Min(maxWidth, (work.Width / scale) - (2 * HintPlacement.ScreenMargin)));
        view.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        var width = Math.Clamp(Math.Ceiling(view.DesiredSize.Width), minWidth, maxWidth);
        view.Width = width;
        view.Measure(new Size(width, double.PositiveInfinity));
        var height = Math.Ceiling(view.DesiredSize.Height);
        var frame = Frame(content, point, caret, (int)Math.Ceiling(width * scale), (int)Math.Ceiling(height * scale), work, scale);

        window!.Title = TypingHintViews.Title(content, strings);
        window.AppWindow.MoveAndResize(new RectInt32(frame.Left, frame.Top, frame.Width, frame.Height));
        ClickThroughWindow.Set(handle, !content.TakesClicks);
        NoActivateWindow.ShowAt(handle, frame);
        visible = true;

        // Logo hints pop in at once (0.01 s); the others use the M6 open (Mac DS.Motion.m6PopupOpen) or the reduced fade.
        if (!content.PlacesAtText)
        {
            TypingHintViews.Fade(root, 0, 1, TimeSpan.FromSeconds(reduceMotion ? 0.15 : 0.18), TimeSpan.Zero);
        }

        onShown();
        Announce(TypingHintViews.Announcement(content, strings));
    }

    /// <summary>Fades out in 0.15 s; <see cref="IsVisible"/> is false at once (a fading hint is never live).</summary>
    public void Hide()
    {
        generation++;
        if (!visible || root is null)
        {
            visible = false;
            return;
        }

        visible = false;
        var current = generation;
        TypingHintViews.Fade(root, root.Opacity, 0, FadeOut, TimeSpan.Zero, () =>
        {
            if (current == generation && handle != 0)
            {
                NoActivateWindow.Hide(handle);
            }
        });
    }

    public void Dispose()
    {
        visible = false;
        window?.Close();
        window = null;
        handle = 0;
    }

    /// <summary>
    /// Port of: TypingHintPlacement.frame. The logo hints sit right of the text end, centred on its line (the in-place
    /// translation's rule); the rest right of and below the pointer. Both stay 8 epx inside the work area.
    /// </summary>
    public static PixelRect Frame(TypingHintContent content, (int X, int Y) point, CaretRect? caret, int width, int height, PixelRect work, double scale)
    {
        var margin = (int)Math.Round(HintPlacement.ScreenMargin * scale);
        int x;
        int y;
        if (content.PlacesAtText && caret is { } c)
        {
            x = (int)Math.Round(c.Right + (PasteMarkPlan.Gap * scale));
            y = (int)Math.Round(c.MidY - (height / 2.0));
        }
        else
        {
            x = point.X + (int)Math.Round(HintPlacement.OffsetX * scale);
            y = point.Y + (int)Math.Round(content.Gap * scale);
        }

        x = Math.Min(Math.Max(x, work.Left + margin), work.Right - width - margin);
        y = Math.Min(Math.Max(y, work.Top + margin), work.Bottom - height - margin);
        return new PixelRect(x, y, x + width, y + height);
    }

    private void Announce(string text)
    {
        if (root is null)
        {
            return;
        }

        var peer = FrameworkElementAutomationPeer.FromElement(root) ?? FrameworkElementAutomationPeer.CreatePeerForElement(root);
        peer?.RaiseNotificationEvent(AutomationNotificationKind.Other, AutomationNotificationProcessing.MostRecent, text, "DidunyTypingHint");
    }

    private void EnsureWindow()
    {
        if (window is not null)
        {
            return;
        }

        root = new Grid { FlowDirection = FlowDirection.LeftToRight };
        window = new Window { Content = root, Title = "Diduny" };
        root.Loaded += (_, _) => root.Background = Main.Controls.ThemeBrushes.Get(root, "PanelBrush");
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
}
