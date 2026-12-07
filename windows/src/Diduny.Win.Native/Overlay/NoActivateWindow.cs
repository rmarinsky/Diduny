using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.Graphics.Dwm;
using Windows.Win32.UI.Shell;
using Windows.Win32.UI.WindowsAndMessaging;

namespace Diduny.Win.Native.Overlay;

/// <summary>
/// Spec 04 section 9.1: makes a top-level window (the WinUI edge panel) a topmost tool window that never takes
/// focus. <c>WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW | WS_EX_TOPMOST</c>, <c>WM_MOUSEACTIVATE</c> answers
/// <c>MA_NOACTIVATE</c>, shown with <c>SW_SHOWNOACTIVATE</c>. Clicks reach the controls on the first click; the app
/// the user types in keeps the foreground and the caret.
/// </summary>
public static unsafe class NoActivateWindow
{
    private const nuint SubclassId = 0x44494459; // "DIDY"
    private static readonly SUBCLASSPROC Subclass = SubclassProc;

    /// <summary>Sets the styles and the mouse-activate answer. Call before the first show, and again after it
    /// (WinUI may reset extended styles on show).</summary>
    public static void Apply(nint handle)
    {
        var hwnd = new HWND(handle);
        var ex = (WINDOW_EX_STYLE)PInvoke.GetWindowLongPtr(hwnd, WINDOW_LONG_PTR_INDEX.GWL_EXSTYLE);
        ex |= WINDOW_EX_STYLE.WS_EX_NOACTIVATE | WINDOW_EX_STYLE.WS_EX_TOOLWINDOW | WINDOW_EX_STYLE.WS_EX_TOPMOST;
        ex &= ~WINDOW_EX_STYLE.WS_EX_APPWINDOW;
        PInvoke.SetWindowLongPtr(hwnd, WINDOW_LONG_PTR_INDEX.GWL_EXSTYLE, (nint)ex);
        PInvoke.SetWindowSubclass(hwnd, Subclass, SubclassId, 0);
    }

    /// <summary>Windows 11: the system corner, 8 px (spec 06 section 3.2). Windows 10 ignores it (square corners).</summary>
    public static void SetRoundCorners(nint handle, bool round)
    {
        var preference = round ? DWM_WINDOW_CORNER_PREFERENCE.DWMWCP_ROUND : DWM_WINDOW_CORNER_PREFERENCE.DWMWCP_DONOTROUND;
        PInvoke.DwmSetWindowAttribute(new HWND(handle), DWMWINDOWATTRIBUTE.DWMWA_WINDOW_CORNER_PREFERENCE, &preference, sizeof(DWM_WINDOW_CORNER_PREFERENCE));

        // Windows 11 draws its own light 1 px frame around the window, on top of the panel's own LineBrush
        // hairline; it reads as a focus ring. DWMWA_COLOR_NONE turns the system frame off (Windows 10 ignores it).
        var none = DwmColorNone;
        PInvoke.DwmSetWindowAttribute(new HWND(handle), DWMWINDOWATTRIBUTE.DWMWA_BORDER_COLOR, &none, sizeof(uint));
    }

    private const uint DwmColorNone = 0xFFFFFFFE;

    /// <summary>Shows and places the window (physical pixels) above other topmost windows, without activation.</summary>
    public static void ShowAt(nint handle, PixelRect frame)
    {
        var hwnd = new HWND(handle);
        PInvoke.SetWindowPos(hwnd, HWND.HWND_TOPMOST, frame.Left, frame.Top, frame.Width, frame.Height,
            SET_WINDOW_POS_FLAGS.SWP_NOACTIVATE);
        PInvoke.ShowWindow(hwnd, SHOW_WINDOW_CMD.SW_SHOWNOACTIVATE);
        PInvoke.SetWindowPos(hwnd, HWND.HWND_TOPMOST, 0, 0, 0, 0,
            SET_WINDOW_POS_FLAGS.SWP_NOACTIVATE | SET_WINDOW_POS_FLAGS.SWP_NOMOVE | SET_WINDOW_POS_FLAGS.SWP_NOSIZE);
    }

    /// <summary>Moves the window (physical pixels) without a size change or activation (a header drag).</summary>
    public static void MoveTo(nint handle, int left, int top) =>
        PInvoke.SetWindowPos(new HWND(handle), HWND.HWND_TOPMOST, left, top, 0, 0,
            SET_WINDOW_POS_FLAGS.SWP_NOACTIVATE | SET_WINDOW_POS_FLAGS.SWP_NOSIZE);

    /// <summary>The window rectangle in physical pixels.</summary>
    public static PixelRect Frame(nint handle)
    {
        PInvoke.GetWindowRect(new HWND(handle), out var r);
        return new PixelRect(r.left, r.top, r.right, r.bottom);
    }

    /// <summary>The pointer in physical screen pixels.</summary>
    public static (int X, int Y) CursorPosition()
    {
        PInvoke.GetCursorPos(out var p);
        return (p.X, p.Y);
    }

    public static void Hide(nint handle) => PInvoke.ShowWindow(new HWND(handle), SHOW_WINDOW_CMD.SW_HIDE);

    /// <summary>The pointer is inside the window rectangle (hover-out collapse, spec 04 section 6).</summary>
    public static bool ContainsCursor(nint handle)
    {
        PInvoke.GetCursorPos(out var p);
        PInvoke.GetWindowRect(new HWND(handle), out var r);
        return p.X >= r.left && p.X < r.right && p.Y >= r.top && p.Y < r.bottom;
    }

    /// <summary>For the focus checks of the demo harness (spec 04 section 10, check 3).</summary>
    public static nint ForegroundWindow() => (nint)PInvoke.GetForegroundWindow().Value;

    private static LRESULT SubclassProc(HWND hwnd, uint msg, WPARAM wParam, LPARAM lParam, nuint id, nuint data)
    {
        if (msg == PInvoke.WM_MOUSEACTIVATE)
        {
            return new LRESULT((nint)PInvoke.MA_NOACTIVATE);
        }

        if (msg == PInvoke.WM_NCDESTROY)
        {
            PInvoke.RemoveWindowSubclass(hwnd, Subclass, SubclassId);
        }

        return PInvoke.DefSubclassProc(hwnd, msg, wParam, lParam);
    }
}
