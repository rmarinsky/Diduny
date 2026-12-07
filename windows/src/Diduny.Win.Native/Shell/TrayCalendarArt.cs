using Diduny.Win.Core.Calendar.Reminders;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.Graphics.Gdi;

namespace Diduny.Win.Native.Shell;

// Port of: CalendarTimelineView and NextMeetingCard (Diduny/Features/Calendar/CalendarSettingsSection.swift:280-400).
// OPEN-QUESTION Q57: a Win32 menu cannot hold SwiftUI views, so both are owner-drawn menu items (spec 12 section 5.2).

/// <summary>The brand colors of the art (Themes tokens BrandAccentDeep and BrandTintSoft), light and dark menu.</summary>
internal static class TrayArtColors
{
    public static uint Accent(bool dark) => dark ? Rgb(0xE8, 0x48, 0x6B) : Rgb(0xC4, 0x2A, 0x4D);

    public static uint Tint(bool dark) => dark ? Rgb(0x3A, 0x21, 0x29) : Rgb(0xFC, 0xED, 0xF1);

    public static uint Grey(bool dark) => dark ? Rgb(0x8E, 0x8E, 0x93) : Rgb(0x8A, 0x8A, 0x8E);

    public static uint Text(bool dark) => dark ? Rgb(0xF2, 0xF2, 0xF2) : Rgb(0x1C, 0x1C, 0x1E);

    public static uint Secondary(bool dark) => dark ? Rgb(0xB0, 0xB0, 0xB5) : Rgb(0x63, 0x63, 0x66);

    /// <summary>A COLORREF (0x00BBGGRR).</summary>
    public static uint Rgb(byte r, byte g, byte b) => r | ((uint)g << 8) | ((uint)b << 16);
}

/// <summary>Small GDI helpers over the menu's device context; sizes are physical pixels.</summary>
internal static unsafe class TrayArt
{
    public static int Px(double epx, uint dpi) => (int)Math.Round(epx * dpi / 96);

    public static void Capsule(nint hdc, RECT box, uint? fill, uint? stroke, int strokeWidth)
    {
        var dc = new HDC(hdc);
        HGDIOBJ brush = fill is { } f ? (HGDIOBJ)PInvoke.CreateSolidBrush(new COLORREF(f)).Value : PInvoke.GetStockObject(GET_STOCK_OBJECT_FLAGS.NULL_BRUSH);
        HGDIOBJ pen = stroke is { } s ? (HGDIOBJ)PInvoke.CreatePen(PEN_STYLE.PS_SOLID, Math.Max(1, strokeWidth), new COLORREF(s)).Value : PInvoke.GetStockObject(GET_STOCK_OBJECT_FLAGS.NULL_PEN);
        var oldBrush = PInvoke.SelectObject(dc, brush);
        var oldPen = PInvoke.SelectObject(dc, pen);
        var height = box.bottom - box.top;
        PInvoke.RoundRect(dc, box.left, box.top, box.right, box.bottom, height, height);
        PInvoke.SelectObject(dc, oldPen);
        PInvoke.SelectObject(dc, oldBrush);
        if (fill is not null)
        {
            PInvoke.DeleteObject(brush);
        }

        if (stroke is not null)
        {
            PInvoke.DeleteObject(pen);
        }
    }

    public static void Line(nint hdc, int x0, int y0, int x1, int y1, uint color, int width)
    {
        var dc = new HDC(hdc);
        var pen = (HGDIOBJ)PInvoke.CreatePen(PEN_STYLE.PS_SOLID, Math.Max(1, width), new COLORREF(color)).Value;
        var old = PInvoke.SelectObject(dc, pen);
        PInvoke.MoveToEx(dc, x0, y0, null);
        PInvoke.LineTo(dc, x1, y1);
        PInvoke.SelectObject(dc, old);
        PInvoke.DeleteObject(pen);
    }

    public static void Text(nint hdc, string text, RECT box, double sizeEpx, int weight, uint color, uint dpi, DRAW_TEXT_FORMAT align)
    {
        var dc = new HDC(hdc);
        var font = new LOGFONTW
        {
            lfHeight = -Px(sizeEpx, dpi),
            lfWeight = weight,
            lfCharSet = FONT_CHARSET.DEFAULT_CHARSET,
            lfQuality = FONT_QUALITY.CLEARTYPE_QUALITY,
        };
        font.lfFaceName = "Segoe UI";
        using var handle = PInvoke.CreateFontIndirect(font);
        var old = PInvoke.SelectObject(dc, (HGDIOBJ)handle.DangerousGetHandle());
        PInvoke.SetBkMode(dc, BACKGROUND_MODE.TRANSPARENT);
        PInvoke.SetTextColor(dc, new COLORREF(color));
        fixed (char* chars = text)
        {
            _ = PInvoke.DrawText(dc, chars, text.Length, &box, align | DRAW_TEXT_FORMAT.DT_SINGLELINE | DRAW_TEXT_FORMAT.DT_NOPREFIX | DRAW_TEXT_FORMAT.DT_END_ELLIPSIS);
        }

        PInvoke.SelectObject(dc, old);
    }
}

/// <summary>
/// The tray timeline (spec 12 section 5.2 item 1): 320 epx wide, inset 12, height 44 + (lanes − 1) × 17; nine hour
/// labels; 14 epx capsules at least 6 wide (past: grey stroke, current: accent, upcoming: tint); a 2.5 epx now line.
/// </summary>
public sealed class TrayTimelineArt(CalendarTimeline timeline, Func<int, string> hourLabel) : ITrayOwnerDraw
{
    private const double Width = 320;
    private const double Inset = 12;
    private const double Capsule = 14;
    private const double LaneStep = 17;
    private const double TrackTop = 20;

    public TraySize Measure(uint dpi) => new(TrayArt.Px(Width, dpi), TrayArt.Px(44 + ((timeline.Lanes - 1) * LaneStep), dpi));

    public void Draw(nint hdc, TrayRect rect, uint dpi, bool isDarkMenu)
    {
        var inset = TrayArt.Px(Inset, dpi);
        var left = rect.Left + inset;
        var width = rect.Width - (2 * inset);
        var labelWidth = TrayArt.Px(28, dpi);
        int X(double position) => left + (int)Math.Round(position * width);

        foreach (var hour in timeline.Hours)
        {
            var x = X(hour.Position);
            var box = new RECT { left = x - (labelWidth / 2), top = rect.Top + TrayArt.Px(4, dpi), right = x + (labelWidth / 2), bottom = rect.Top + TrayArt.Px(16, dpi) };
            TrayArt.Text(hdc, hourLabel(hour.Hour), box, 9.5, 400, TrayArtColors.Secondary(isDarkMenu), dpi, DRAW_TEXT_FORMAT.DT_CENTER);
        }

        var trackTop = rect.Top + TrayArt.Px(TrackTop, dpi);
        var trackBottom = trackTop + TrayArt.Px(Capsule + ((timeline.Lanes - 1) * LaneStep), dpi);
        foreach (var hour in timeline.Hours)
        {
            TrayArt.Line(hdc, X(hour.Position), trackTop, X(hour.Position), trackBottom, TrayArtColors.Grey(isDarkMenu) & 0x00D0D0D0, 1);
        }

        var minimum = TrayArt.Px(6, dpi);
        var stroke = Math.Max(1, TrayArt.Px(1, dpi));
        foreach (var segment in timeline.Segments)
        {
            var x0 = X(segment.From);
            var x1 = Math.Max(x0 + minimum, X(segment.To));
            var top = trackTop + TrayArt.Px(segment.Lane * LaneStep, dpi);
            var box = new RECT { left = x0, top = top, right = x1, bottom = top + TrayArt.Px(Capsule, dpi) };
            switch (segment.Phase)
            {
                case MeetingPhase.Past:
                    TrayArt.Capsule(hdc, box, null, TrayArtColors.Grey(isDarkMenu), stroke);
                    break;
                case MeetingPhase.Current:
                    TrayArt.Capsule(hdc, box, TrayArtColors.Accent(isDarkMenu), TrayArtColors.Accent(isDarkMenu), stroke);
                    break;
                default:
                    TrayArt.Capsule(hdc, box, TrayArtColors.Tint(isDarkMenu), TrayArtColors.Accent(isDarkMenu), stroke);
                    break;
            }
        }

        var now = X(timeline.Now);
        TrayArt.Line(hdc, now, trackTop - TrayArt.Px(3, dpi), now, trackBottom + TrayArt.Px(3, dpi), TrayArtColors.Accent(isDarkMenu), Math.Max(2, TrayArt.Px(2.5, dpi)));
    }
}

/// <summary>The next-meeting item (spec 12 section 5.2 item 2): 320 × 66 epx, headline, title and schedule line.</summary>
public sealed class TrayNextMeetingArt(string headline, string title, string schedule) : ITrayOwnerDraw
{
    public TraySize Measure(uint dpi) => new(TrayArt.Px(320, dpi), TrayArt.Px(66, dpi));

    public void Draw(nint hdc, TrayRect rect, uint dpi, bool isDarkMenu)
    {
        var left = rect.Left + TrayArt.Px(12, dpi);
        var right = rect.Right - TrayArt.Px(12, dpi);
        RECT Row(double top, double height) => new() { left = left, top = rect.Top + TrayArt.Px(top, dpi), right = right, bottom = rect.Top + TrayArt.Px(top + height, dpi) };
        TrayArt.Text(hdc, headline, Row(6, 16), 11, 600, TrayArtColors.Accent(isDarkMenu), dpi, DRAW_TEXT_FORMAT.DT_LEFT);
        TrayArt.Text(hdc, title, Row(23, 20), 13.5, 600, TrayArtColors.Text(isDarkMenu), dpi, DRAW_TEXT_FORMAT.DT_LEFT);
        TrayArt.Text(hdc, schedule, Row(44, 16), 11, 400, TrayArtColors.Secondary(isDarkMenu), dpi, DRAW_TEXT_FORMAT.DT_LEFT);
    }
}

/// <summary>Monitor bounds and focus for the start reminder (spec 12 section 4.2).</summary>
public static unsafe class ReminderScreen
{
    /// <summary>The whole monitor under the point (work area + taskbar), physical pixels, and its scale.</summary>
    public static (Overlay.PixelRect Bounds, double Scale) MonitorAt(int x, int y)
    {
        var monitor = PInvoke.MonitorFromPoint(new System.Drawing.Point(x, y), MONITOR_FROM_FLAGS.MONITOR_DEFAULTTONEAREST);
        var info = new MONITORINFO { cbSize = (uint)sizeof(MONITORINFO) };
        PInvoke.GetMonitorInfo(monitor, &info);
        var m = info.rcMonitor;
        var (_, scale) = Overlay.HintPlacement.MonitorAt(x, y);
        return (new Overlay.PixelRect(m.left, m.top, m.right, m.bottom), scale);
    }

    /// <summary>
    /// Takes the foreground: the start reminder shows from a timer, so Windows may refuse a plain SetForegroundWindow.
    /// Joining the input queue of the window in front lets it through; when it still fails, the Esc rule (Q58) covers it.
    /// </summary>
    public static bool TakeForeground(nint handle)
    {
        var front = PInvoke.GetForegroundWindow();
        var frontThread = PInvoke.GetWindowThreadProcessId(front, null);
        var own = PInvoke.GetCurrentThreadId();
        var attached = frontThread != 0 && frontThread != own && PInvoke.AttachThreadInput(own, frontThread, true);
        try
        {
            return PInvoke.SetForegroundWindow(new HWND(handle));
        }
        finally
        {
            if (attached)
            {
                PInvoke.AttachThreadInput(own, frontThread, false);
            }
        }
    }
}
