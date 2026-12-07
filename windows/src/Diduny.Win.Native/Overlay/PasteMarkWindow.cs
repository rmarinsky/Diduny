using System.Runtime.InteropServices;
using Diduny.Win.Core.PasteMark;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.Graphics.Gdi;
using Windows.Win32.UI.HiDpi;
using Windows.Win32.UI.WindowsAndMessaging;

namespace Diduny.Win.Native.Overlay;

// Port of: PasteMarkController's MarkPanel and LogoBadge animations (Diduny/Features/PasteMark/PasteMarkController.swift,
// LogoBadgeView.swift). Spec 10 section 14.3 and spec 04 section 9.2: a layered, click-through, no-activate, topmost
// tool window of 76 x 76 epx; frames are rendered at the monitor refresh rate while something moves, idle otherwise.
/// <summary>The PasteMark disc. Create and use it on the UI thread (it needs a message loop).</summary>
public sealed unsafe class PasteMarkWindow : IDisposable
{
    private const string ClassName = "DidunyPasteMark";
    private const nuint FrameTimer = 1;
    private const int FrameMs = 16;

    /// <summary>logoAppear: a bouncy spring of 280 ms (spec 06 section 5).</summary>
    private const double AppearSeconds = 0.28;

    /// <summary>logoPhase: a bouncy spring of 300 ms.</summary>
    private const double PhaseSeconds = 0.30;

    /// <summary>Hide: easeIn 150 ms (the timeline's fade).</summary>
    private const double HideSeconds = 0.15;

    /// <summary>The burst: easeOut 350 ms.</summary>
    private const double BurstSeconds = 0.35;

    /// <summary>The arc: one turn per 900 ms.</summary>
    private const double TurnSeconds = 0.9;

    private static readonly WNDPROC WndProcDelegate = StaticWndProc;
    private static readonly Dictionary<nint, PasteMarkWindow> Windows = [];
    private static bool classRegistered;

    private readonly uint[]? logo;
    private readonly int logoSize;
    private HWND hwnd;
    private double scale = 1;
    private BadgePalette palette = BadgePalette.Light;
    private bool reduceMotion;
    private PixelRect frame;
    private PixelRect glideFrom;
    private PixelRect glideTo;
    private double glideStart = double.NaN;
    private double glideSeconds;
    private bool visible;
    private double visibleAt;
    private double hiddenAt = double.NaN;
    private double hideSeconds = HideSeconds;
    private double doneAt = double.NaN;
    private double burstAt = double.NaN;
    private bool timerOn;

    /// <param name="logo">The app logo as premultiplied BGRA, <paramref name="logoSize"/> square; null draws the disc only.</param>
    public PasteMarkWindow(uint[]? logo, int logoSize)
    {
        this.logo = logo;
        this.logoSize = logoSize;
        RegisterClass();
        hwnd = PInvoke.CreateWindowEx(
            WINDOW_EX_STYLE.WS_EX_LAYERED | WINDOW_EX_STYLE.WS_EX_TRANSPARENT | WINDOW_EX_STYLE.WS_EX_NOACTIVATE
                | WINDOW_EX_STYLE.WS_EX_TOOLWINDOW | WINDOW_EX_STYLE.WS_EX_TOPMOST,
            ClassName,
            string.Empty,
            WINDOW_STYLE.WS_POPUP,
            0, 0, 1, 1,
            HWND.Null, null, null, null);
        Windows[(nint)hwnd.Value] = this;
    }

    /// <summary>The disc at <paramref name="caret"/> (physical pixels), waiting: the arc spins.</summary>
    public void Show(CaretRect caret, bool reduceMotion)
    {
        this.reduceMotion = reduceMotion;
        palette = EdgeTabWindow.IsLightTheme() ? BadgePalette.Light : BadgePalette.Dark;
        frame = FrameAt(caret);
        glideStart = double.NaN;
        doneAt = double.NaN;
        burstAt = double.NaN;
        hiddenAt = double.NaN;
        visible = true;
        visibleAt = Now;
        Tick();
        PInvoke.ShowWindow(hwnd, SHOW_WINDOW_CMD.SW_SHOWNOACTIVATE);
        PInvoke.SetWindowPos(hwnd, HWND.HWND_TOPMOST, 0, 0, 0, 0,
            SET_WINDOW_POS_FLAGS.SWP_NOACTIVATE | SET_WINDOW_POS_FLAGS.SWP_NOMOVE | SET_WINDOW_POS_FLAGS.SWP_NOSIZE);
        StartTimer();
    }

    /// <summary>The arc stops and closes into the ring; scale 1.15; the check badge pops in.</summary>
    public void Done()
    {
        doneAt = Now;
        StartTimer();
    }

    /// <summary>Slides to the pasted end, cubic-bezier(0.2, 0.9, 0.3, 1).</summary>
    public void Glide(CaretRect caret, TimeSpan duration)
    {
        var target = FrameAt(caret);
        if (target == frame)
        {
            return;
        }

        glideFrom = frame;
        glideTo = target;
        glideSeconds = duration.TotalSeconds;
        glideStart = Now;
        StartTimer();
    }

    /// <summary>The six sparks (none under reduce motion).</summary>
    public void Pulse()
    {
        if (!reduceMotion)
        {
            burstAt = Now;
            StartTimer();
        }
    }

    public void FadeOut(TimeSpan duration)
    {
        if (!visible)
        {
            return;
        }

        visible = false;
        hideSeconds = duration.TotalSeconds;
        hiddenAt = Now;
        StartTimer();
    }

    public void Hide()
    {
        visible = false;
        hiddenAt = double.NaN;
        StopTimer();
        PInvoke.ShowWindow(hwnd, SHOW_WINDOW_CMD.SW_HIDE);
    }

    public void Dispose()
    {
        if (hwnd != HWND.Null)
        {
            StopTimer();
            Windows.Remove((nint)hwnd.Value);
            PInvoke.DestroyWindow(hwnd);
            hwnd = HWND.Null;
        }
    }

    private static double Now => Environment.TickCount64 / 1000.0;

    /// <summary>The window frame for a caret and the scale of its monitor.</summary>
    private PixelRect FrameAt(CaretRect caret)
    {
        var monitor = PInvoke.MonitorFromPoint(new System.Drawing.Point((int)caret.X, (int)caret.Y), MONITOR_FROM_FLAGS.MONITOR_DEFAULTTONEAREST);
        var info = new MONITORINFO { cbSize = (uint)sizeof(MONITORINFO) };
        PInvoke.GetMonitorInfo(monitor, &info);
        PInvoke.GetDpiForMonitor(monitor, MONITOR_DPI_TYPE.MDT_EFFECTIVE_DPI, out var dpi, out _);
        scale = dpi == 0 ? 1 : dpi / 96.0;
        var w = info.rcWork;
        var r = PasteMarkPlan.WindowFrame(caret, new CaretRect(w.left, w.top, w.right - w.left, w.bottom - w.top), scale);
        return new PixelRect((int)r.X, (int)r.Y, (int)(r.X + r.Width), (int)(r.Y + r.Height));
    }

    private void Tick()
    {
        var now = Now;
        var moving = false;
        var at = frame;
        if (!double.IsNaN(glideStart))
        {
            var t = Math.Clamp((now - glideStart) / glideSeconds, 0, 1);
            var e = Bezier(0.2, 0.9, 0.3, 1.0, t);
            at = new PixelRect(
                Lerp(glideFrom.Left, glideTo.Left, e), Lerp(glideFrom.Top, glideTo.Top, e),
                Lerp(glideFrom.Left, glideTo.Left, e) + glideTo.Width, Lerp(glideFrom.Top, glideTo.Top, e) + glideTo.Height);
            moving = t < 1;
            if (!moving)
            {
                glideStart = double.NaN;
                frame = glideTo;
            }
        }

        // Appear: scale 0.4 → 1 with overshoot, opacity in 150 ms; hide: easeIn to 0.4 and 0. Reduced: opacity only.
        double badgeScale, opacity;
        if (visible)
        {
            var t = (now - visibleAt) / (reduceMotion ? HideSeconds : AppearSeconds);
            badgeScale = reduceMotion ? 1 : 0.4 + (0.6 * Back(Math.Clamp(t, 0, 1)));
            opacity = Math.Clamp((now - visibleAt) / HideSeconds, 0, 1);
            moving |= t < 1;
        }
        else
        {
            var t = double.IsNaN(hiddenAt) ? 1 : Math.Clamp((now - hiddenAt) / hideSeconds, 0, 1);
            var e = t * t;
            badgeScale = reduceMotion ? 1 : 1 - (0.6 * e);
            opacity = 1 - e;
            moving |= t < 1;
        }

        var done = !double.IsNaN(doneAt);
        double ring = 0, check = 0;
        double? arc = null;
        if (done)
        {
            var timeline = PasteMarkPlan.TimelineFor(reduceMotion);
            var ringT = Math.Clamp((now - doneAt) / timeline.RingClose, 0, 1);
            var phaseT = Math.Clamp((now - doneAt) / PhaseSeconds, 0, 1);
            ring = ringT;
            check = reduceMotion ? 1 : 0.2 + (0.8 * Back(phaseT));
            badgeScale *= reduceMotion ? 1 : 1 + (0.15 * Back(phaseT));
            moving |= ringT < 1 || phaseT < 1;
        }
        else if (!reduceMotion)
        {
            arc = now / TurnSeconds % 1;
            moving |= visible;
        }
        else
        {
            // Reduce motion: the arc stays still.
            arc = 0;
        }

        double? burst = null;
        if (!double.IsNaN(burstAt))
        {
            var t = Math.Clamp((now - burstAt) / BurstSeconds, 0, 1);
            burst = 1 - ((1 - t) * (1 - t));
            moving |= t < 1;
            if (t >= 1)
            {
                burstAt = double.NaN;
                burst = null;
            }
        }

        var pixels = PasteMarkRenderer.Render(at.Width, scale, palette, new BadgeFrame(badgeScale, arc, ring, check, burst), logo, logoSize);
        EdgeTabWindow.UpdateLayered(hwnd, at, pixels, opacity);
        if (!moving)
        {
            StopTimer();
            if (!visible)
            {
                PInvoke.ShowWindow(hwnd, SHOW_WINDOW_CMD.SW_HIDE);
            }
        }
    }

    /// <summary>easeOutBack: a spring with one overshoot (bouncy).</summary>
    private static double Back(double t)
    {
        const double c1 = 1.70158;
        const double c3 = c1 + 1;
        return 1 + (c3 * Math.Pow(t - 1, 3)) + (c1 * Math.Pow(t - 1, 2));
    }

    private static int Lerp(int a, int b, double t) => (int)Math.Round(a + ((b - a) * t));

    /// <summary>CSS cubic-bezier(x1, y1, x2, y2) at progress <paramref name="t"/>.</summary>
    private static double Bezier(double x1, double y1, double x2, double y2, double t)
    {
        static double Curve(double a, double b, double s) => (3 * a * s * (1 - s) * (1 - s)) + (3 * b * s * s * (1 - s)) + (s * s * s);
        double lo = 0, hi = 1, s = t;
        for (var i = 0; i < 24; i++)
        {
            s = (lo + hi) / 2;
            if (Curve(x1, x2, s) < t)
            {
                lo = s;
            }
            else
            {
                hi = s;
            }
        }

        return Curve(y1, y2, s);
    }

    private void StartTimer()
    {
        if (!timerOn)
        {
            timerOn = true;
            PInvoke.SetTimer(hwnd, FrameTimer, FrameMs, null);
        }
    }

    private void StopTimer()
    {
        if (timerOn)
        {
            timerOn = false;
            PInvoke.KillTimer(hwnd, FrameTimer);
        }
    }

    private static void RegisterClass()
    {
        if (classRegistered)
        {
            return;
        }

        fixed (char* name = ClassName)
        {
            var wc = new WNDCLASSEXW
            {
                cbSize = (uint)Marshal.SizeOf<WNDCLASSEXW>(),
                lpfnWndProc = WndProcDelegate,
                hInstance = (HINSTANCE)PInvoke.GetModuleHandle((string?)null).DangerousGetHandle(),
                lpszClassName = name,
            };
            PInvoke.RegisterClassEx(wc);
        }

        classRegistered = true;
    }

    private static LRESULT StaticWndProc(HWND hwnd, uint msg, WPARAM wParam, LPARAM lParam)
    {
        if (msg == PInvoke.WM_MOUSEACTIVATE)
        {
            return new LRESULT((nint)PInvoke.MA_NOACTIVATE);
        }

        if (msg == PInvoke.WM_TIMER && Windows.TryGetValue((nint)hwnd.Value, out var window))
        {
            window.Tick();
            return default;
        }

        return PInvoke.DefWindowProc(hwnd, msg, wParam, lParam);
    }
}
