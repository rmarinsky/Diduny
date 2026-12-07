using Windows.Win32;
using Windows.Win32.Graphics.Gdi;
using Windows.Win32.UI.HiDpi;

namespace Diduny.Win.Native.Overlay;

// Port of: TypingHintPlacement.origin (Diduny/Features/TypingHints/TypingHintPanel.swift), Papuga's rule, with the
// y axis flipped for Windows (down is +y): right of and below the point, kept inside the work area.
/// <summary>Where a hint goes, in physical pixels.</summary>
public static unsafe class HintPlacement
{
    /// <summary>Distance from the work area edges, epx.</summary>
    public const double ScreenMargin = 8;

    /// <summary>Right of the point, epx.</summary>
    public const double OffsetX = 14;

    /// <summary>Between the point and the hint's top edge, epx.</summary>
    public const double Gap = 6;

    /// <summary>The frame of a <paramref name="width"/> × <paramref name="height"/> px hint near the point.</summary>
    public static PixelRect Frame(int pointX, int pointY, int width, int height, PixelRect work, double scale)
    {
        var margin = DockGeometry.Px(ScreenMargin, scale);
        var x = Math.Min(Math.Max(pointX + DockGeometry.Px(OffsetX, scale), work.Left + margin), work.Right - width - margin);
        var y = Math.Min(Math.Max(pointY + DockGeometry.Px(Gap, scale), work.Top + margin), work.Bottom - height - margin);
        return new PixelRect(x, y, x + width, y + height);
    }

    /// <summary>The mouse position, physical pixels.</summary>
    public static (int X, int Y) CursorPosition()
    {
        PInvoke.GetCursorPos(out var p);
        return (p.X, p.Y);
    }

    /// <summary>The work area and the scale (DPI / 96) of the monitor nearest to the point.</summary>
    public static (PixelRect Work, double Scale) MonitorAt(int x, int y)
    {
        var monitor = PInvoke.MonitorFromPoint(new System.Drawing.Point(x, y), MONITOR_FROM_FLAGS.MONITOR_DEFAULTTONEAREST);
        var info = new MONITORINFO { cbSize = (uint)sizeof(MONITORINFO) };
        PInvoke.GetMonitorInfo(monitor, &info);
        var w = info.rcWork;
        PInvoke.GetDpiForMonitor(monitor, MONITOR_DPI_TYPE.MDT_EFFECTIVE_DPI, out var dpiX, out _);
        return (new PixelRect(w.left, w.top, w.right, w.bottom), dpiX == 0 ? 1 : dpiX / 96.0);
    }
}
