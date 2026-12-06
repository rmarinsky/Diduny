using Diduny.Win.Native.Overlay;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Windows.Foundation;
using Windows.Graphics;

namespace Diduny.Win.Hints;

/// <summary>The look of a hint.</summary>
internal enum HintStyle
{
    /// <summary>Neutral note, for example "Select text to translate" (Mac: text cursor symbol, secondary colour).</summary>
    Info,

    /// <summary>Work in progress, for example "Translating…": a spinning ring.</summary>
    Working,

    /// <summary>Done, for example "Translated" or "Swapped": a check mark.</summary>
    Success,

    /// <summary>Failed, for example "Translation failed. Original text kept." or "Layout not switched": a warning sign.</summary>
    Failure,
}

/// <summary>
/// A small topmost hint that never takes focus (<see cref="NoActivateWindow"/>), so the paste lands in the app in front.
/// It shows a short text right of and below a screen point (default: the mouse) for a time, then hides. One hint at a
/// time: a new <see cref="Show"/> replaces the old one, and the old time-out no longer hides it. The texts come from the
/// callers (Strings, EN and UK). Safe to call from any thread.
/// </summary>
internal sealed class HintWindow : IDisposable
{
    private readonly DispatcherQueue dispatcher;
    private Window? window;
    private HintView? view;
    private nint handle;
    private int generation;

    public HintWindow(DispatcherQueue dispatcher) => this.dispatcher = dispatcher;

    /// <summary>
    /// Shows <paramref name="text"/> near <paramref name="anchor"/> (physical pixels; null = the mouse). With a
    /// <paramref name="duration"/>, hides after it; without, stays until the next <see cref="Show"/> or <see cref="Hide"/>
    /// (the in-place "Translating…" badge). To move a shown badge to the end of the selection, show it again there.
    /// </summary>
    public void Show(string text, HintStyle style, TimeSpan? duration = null, (int X, int Y)? anchor = null)
    {
        ArgumentNullException.ThrowIfNull(text);
        var current = Interlocked.Increment(ref generation);
        dispatcher.TryEnqueue(() => Present(current, text, style, duration, anchor));
    }

    public void Hide()
    {
        var current = Interlocked.Increment(ref generation);
        dispatcher.TryEnqueue(() =>
        {
            if (current == Volatile.Read(ref generation) && handle != 0)
            {
                NoActivateWindow.Hide(handle);
            }
        });
    }

    public void Dispose()
    {
        Interlocked.Increment(ref generation);
        dispatcher.TryEnqueue(() =>
        {
            window?.Close();
            window = null;
            view = null;
            handle = 0;
        });
    }

    private void Present(int current, string text, HintStyle style, TimeSpan? duration, (int X, int Y)? anchor)
    {
        if (current != Volatile.Read(ref generation))
        {
            return;
        }

        EnsureWindow();
        view!.Apply(text, style);

        var (x, y) = anchor ?? HintPlacement.CursorPosition();
        var (work, scale) = HintPlacement.MonitorAt(x, y);
        view.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        var width = (int)Math.Ceiling(view.DesiredSize.Width * scale);
        var height = (int)Math.Ceiling(view.DesiredSize.Height * scale);
        var frame = HintPlacement.Frame(x, y, width, height, work, scale);

        window!.AppWindow.MoveAndResize(new RectInt32(frame.Left, frame.Top, frame.Width, frame.Height));
        NoActivateWindow.ShowAt(handle, frame);
        view.Announce(text, style);

        if (duration is { } visible)
        {
            _ = HideLaterAsync(current, visible);
        }
    }

    private async Task HideLaterAsync(int current, TimeSpan delay)
    {
        await Task.Delay(delay).ConfigureAwait(false);
        dispatcher.TryEnqueue(() =>
        {
            if (current == Volatile.Read(ref generation) && handle != 0)
            {
                NoActivateWindow.Hide(handle);
            }
        });
    }

    private void EnsureWindow()
    {
        if (window is not null)
        {
            return;
        }

        view = new HintView();
        window = new Window { Content = view, Title = "Diduny" };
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
