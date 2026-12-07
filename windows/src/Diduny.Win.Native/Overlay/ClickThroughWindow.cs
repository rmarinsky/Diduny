using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.UI.WindowsAndMessaging;

namespace Diduny.Win.Native.Overlay;

/// <summary>
/// P8 S4: the typing hints that take no clicks (the receipt and "Swapped", spec 13 section 7) let the mouse through
/// to the app under them (<c>WS_EX_TRANSPARENT</c>, with <c>WS_EX_LAYERED</c> so hit-testing skips the window).
/// </summary>
public static class ClickThroughWindow
{
    public static void Set(nint handle, bool clickThrough)
    {
        var hwnd = new HWND(handle);
        var ex = (WINDOW_EX_STYLE)PInvoke.GetWindowLongPtr(hwnd, WINDOW_LONG_PTR_INDEX.GWL_EXSTYLE);
        var next = clickThrough
            ? ex | WINDOW_EX_STYLE.WS_EX_TRANSPARENT | WINDOW_EX_STYLE.WS_EX_LAYERED
            : ex & ~WINDOW_EX_STYLE.WS_EX_TRANSPARENT;
        if (next != ex)
        {
            PInvoke.SetWindowLongPtr(hwnd, WINDOW_LONG_PTR_INDEX.GWL_EXSTYLE, (nint)next);
        }

        if (clickThrough)
        {
            // A layered window draws nothing until it has attributes: keep it fully opaque.
            PInvoke.SetLayeredWindowAttributes(hwnd, new COLORREF(0), 255, LAYERED_WINDOW_ATTRIBUTES_FLAGS.LWA_ALPHA);
        }
    }
}
