using System.Runtime.InteropServices;
using Diduny.Win.Core.Logging;
using Microsoft.Win32;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.Graphics.Gdi;
using Windows.Win32.UI.HiDpi;
using Windows.Win32.UI.Input.KeyboardAndMouse;
using Windows.Win32.UI.WindowsAndMessaging;

namespace Diduny.Win.Native.Overlay;

/// <summary>
/// P0 edge-tab spike (spec 04 sections 2-4 and 9). A layered, transparent, no-activate, topmost tool window that
/// docks flush to a work-area edge, re-docks by drag to the nearest edge of the monitor under the pointer, hides
/// 3 s after it shows, and comes back when the pointer touches the docked monitor edge. It never takes focus, so the
/// caret stays in the app in front. Must be created on a thread with a message loop (the UI thread).
/// </summary>
public sealed unsafe class EdgeTabWindow : IDisposable
{
    public const double AutoHideDelay = 3.0;
    public const int FadeOutMs = 250;
    public const int FadeInMs = 150;
    public const int RevealPollMs = 50;
    public const double DragThresholdEpx = 2;

    private const string ClassName = "DidunyEdgeTab";
    private const nuint AutoHideTimer = 1;
    private const nuint FadeTimer = 2;
    private const nuint RevealTimer = 3;
    private const int FrameMs = 16;
    private const uint SPI_SETWORKAREA = 0x002F;

    private static readonly WNDPROC WndProcDelegate = StaticWndProc;
    private static readonly Dictionary<nint, EdgeTabWindow> Windows = [];
    private static bool classRegistered;

    private HWND hwnd;
    private Dock dock;
    private string? monitorDevice;
    private PixelRect monitorRect;
    private PixelRect workRect;
    private double scale = 1;
    private bool live;
    private bool hovering;
    private bool pressed;
    private bool dragging;
    private System.Drawing.Point pressPoint;
    private System.Drawing.Point pressOffset;
    private double opacity = 1;
    private double fadeFrom;
    private double fadeTo;
    private long fadeStart;
    private int fadeMs;
    private bool hidden;
    private bool concealed;
    private bool keepVisible;

    public EdgeTabWindow(Dock? savedDock, string? savedMonitorDevice, string accessibleName)
    {
        RegisterClass();
        hwnd = PInvoke.CreateWindowEx(
            WINDOW_EX_STYLE.WS_EX_NOACTIVATE | WINDOW_EX_STYLE.WS_EX_TOOLWINDOW | WINDOW_EX_STYLE.WS_EX_TOPMOST | WINDOW_EX_STYLE.WS_EX_LAYERED,
            ClassName,
            accessibleName,
            WINDOW_STYLE.WS_POPUP,
            0, 0, 1, 1,
            HWND.Null, null, null, null);
        Windows[(nint)hwnd.Value] = this;
        monitorDevice = savedMonitorDevice;
        ResolveMonitor(savedDock);
    }

    /// <summary>The pointer entered the idle tab (P1: home opens).</summary>
    public event Action? HoverEntered;

    /// <summary>A click without a drag (P1: home opens, or the live panel comes back).</summary>
    public event Action? Clicked;

    /// <summary>The user re-docked the tab. Save the edge, the offset and the monitor device.</summary>
    public event Action<Dock, string?>? DockChanged;

    public nint Handle => (nint)hwnd.Value;

    public Dock CurrentDock => dock;

    public PixelRect CurrentFrame { get; private set; }

    public bool IsHidden => hidden;

    /// <summary>Work area of the docked monitor, physical pixels.</summary>
    public PixelRect WorkArea => workRect;

    /// <summary>DPI / 96 of the docked monitor.</summary>
    public double Scale => scale;

    /// <summary>The frame of an expanded panel of (w, h) epx at the tab's dock (spec 04 section 3.2).</summary>
    public PixelRect PanelFrame(double widthEpx, double heightEpx)
    {
        ResolveMonitor(dock);
        var h = Math.Min(DockGeometry.Px(heightEpx, scale), workRect.Height);
        return DockGeometry.Frame(dock, DockGeometry.Px(widthEpx, scale), h, workRect, scale);
    }

    /// <summary>Hides the tab at once while the expanded panel shows. No auto-hide and no edge reveal until
    /// <see cref="Show"/>.</summary>
    public void Conceal()
    {
        PInvoke.KillTimer(hwnd, AutoHideTimer);
        PInvoke.KillTimer(hwnd, FadeTimer);
        PInvoke.KillTimer(hwnd, RevealTimer);
        hovering = false;
        concealed = true;
        PInvoke.ShowWindow(hwnd, SHOW_WINDOW_CMD.SW_HIDE);
    }

    /// <summary>
    /// The setup guide from Capture panel on: the tab stays on screen (no auto-hide) so the user can find it and open
    /// the panel. False: the 3 s auto-hide comes back. While the expanded panel shows, the tab stays concealed.
    /// </summary>
    public bool KeepVisible
    {
        get => keepVisible;
        set
        {
            if (keepVisible == value)
            {
                return;
            }

            keepVisible = value;
            Log.Ui.Info($"edge tab keepVisible={value}");
            if (concealed)
            {
                return;
            }

            if (value)
            {
                Show();
            }
            else if (!hidden)
            {
                ArmAutoHide();
            }
        }
    }

    /// <summary>The live-minimized look: the red dot replaces the grip; hover does nothing.</summary>
    public bool Live
    {
        get => live;
        set
        {
            live = value;
            Render();
        }
    }

    public void Show()
    {
        hidden = false;
        concealed = false;
        PInvoke.KillTimer(hwnd, RevealTimer);
        Place();
        PInvoke.ShowWindow(hwnd, SHOW_WINDOW_CMD.SW_SHOWNOACTIVATE);
        PInvoke.SetWindowPos(hwnd, HWND.HWND_TOPMOST, 0, 0, 0, 0,
            SET_WINDOW_POS_FLAGS.SWP_NOACTIVATE | SET_WINDOW_POS_FLAGS.SWP_NOMOVE | SET_WINDOW_POS_FLAGS.SWP_NOSIZE);
        StartFade(opacity, 1, FadeInMs);
        ArmAutoHide();
    }

    public void Dispose()
    {
        if (hwnd != HWND.Null)
        {
            Windows.Remove((nint)hwnd.Value);
            PInvoke.DestroyWindow(hwnd);
            hwnd = HWND.Null;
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
                hCursor = PInvoke.LoadCursor(HINSTANCE.Null, PInvoke.IDC_ARROW),
                lpszClassName = name,
            };
            PInvoke.RegisterClassEx(wc);
        }

        classRegistered = true;
    }

    private static LRESULT StaticWndProc(HWND hwnd, uint msg, WPARAM wParam, LPARAM lParam) =>
        Windows.TryGetValue((nint)hwnd.Value, out var window)
            ? window.WndProc(hwnd, msg, wParam, lParam)
            : PInvoke.DefWindowProc(hwnd, msg, wParam, lParam);

    private LRESULT WndProc(HWND h, uint msg, WPARAM wParam, LPARAM lParam)
    {
        switch (msg)
        {
            case PInvoke.WM_MOUSEACTIVATE:
                return new LRESULT((nint)PInvoke.MA_NOACTIVATE);
            case PInvoke.WM_MOUSEMOVE:
                OnMouseMove();
                return default;
            case PInvoke.WM_MOUSELEAVE:
                hovering = false;
                return default;
            case PInvoke.WM_LBUTTONDOWN:
                OnButtonDown();
                return default;
            case PInvoke.WM_LBUTTONUP:
                OnButtonUp();
                return default;
            case PInvoke.WM_CAPTURECHANGED:
                pressed = false;
                dragging = false;
                return default;
            case PInvoke.WM_TIMER:
                OnTimer(wParam.Value);
                return default;
            case PInvoke.WM_DPICHANGED:
            case PInvoke.WM_DISPLAYCHANGE:
                ResolveMonitor(dock);
                Place();
                return default;
            case PInvoke.WM_SETTINGCHANGE:
                if (wParam.Value == SPI_SETWORKAREA)
                {
                    ResolveMonitor(dock);
                    Place();
                }
                else
                {
                    // ImmersiveColorSet: the light/dark theme may have changed.
                    Render();
                }

                return default;
        }

        return PInvoke.DefWindowProc(h, msg, wParam, lParam);
    }

    private void OnMouseMove()
    {
        if (!hovering)
        {
            hovering = true;
            var tme = new TRACKMOUSEEVENT { cbSize = (uint)sizeof(TRACKMOUSEEVENT), dwFlags = TRACKMOUSEEVENT_FLAGS.TME_LEAVE, hwndTrack = hwnd };
            PInvoke.TrackMouseEvent(ref tme);
            if (!live && !pressed)
            {
                // Spec 04 section 4: hover over the idle tab opens home. Hover over the red dot does nothing.
                HoverEntered?.Invoke();
            }
        }

        if (!pressed)
        {
            return;
        }

        PInvoke.GetCursorPos(out var p);
        var threshold = DockGeometry.Px(DragThresholdEpx, scale);
        if (!dragging && (Math.Abs(p.X - pressPoint.X) >= threshold || Math.Abs(p.Y - pressPoint.Y) >= threshold))
        {
            dragging = true;
        }

        if (dragging)
        {
            // The window follows the pointer; the cursor offset in the window stays the same.
            PInvoke.SetWindowPos(hwnd, HWND.HWND_TOPMOST, p.X - pressOffset.X, p.Y - pressOffset.Y, 0, 0,
                SET_WINDOW_POS_FLAGS.SWP_NOACTIVATE | SET_WINDOW_POS_FLAGS.SWP_NOSIZE);
        }
    }

    private void OnButtonDown()
    {
        pressed = true;
        dragging = false;
        PInvoke.GetCursorPos(out pressPoint);
        PInvoke.GetWindowRect(hwnd, out var r);
        pressOffset = new System.Drawing.Point { X = pressPoint.X - r.left, Y = pressPoint.Y - r.top };
        PInvoke.SetCapture(hwnd);
    }

    private void OnButtonUp()
    {
        var wasDragging = dragging;
        pressed = false;
        dragging = false;
        PInvoke.ReleaseCapture();

        if (!wasDragging)
        {
            Clicked?.Invoke();
            return;
        }

        PInvoke.GetCursorPos(out var p);
        PInvoke.GetWindowRect(hwnd, out var r);
        UseMonitorAt(p);
        var frame = new PixelRect(r.left, r.top, r.right, r.bottom);
        dock = DockGeometry.NearestDock(frame, workRect, scale);
        Log.Ui.Info($"edge tab docked edge={Log.Public(DockGeometry.EdgeName(dock.Edge))} offset={dock.Offset:0}");
        DockChanged?.Invoke(dock, monitorDevice);
        // Spec 04 section 3.3: the collapsed tab moves with a 240 ms frameEase move. P0 snaps (allowed on Windows).
        Place();
        ArmAutoHide();
    }

    private void OnTimer(nuint id)
    {
        switch (id)
        {
            case AutoHideTimer:
                PInvoke.KillTimer(hwnd, AutoHideTimer);
                if (keepVisible)
                {
                    break;
                }

                if (hovering || pressed || dragging)
                {
                    ArmAutoHide();
                }
                else
                {
                    StartFade(opacity, 0, FadeOutMs);
                }

                break;
            case FadeTimer:
                StepFade();
                break;
            case RevealTimer:
                PInvoke.GetCursorPos(out var p);
                if (DockGeometry.IsAtRevealEdge(dock.Edge, p.X, p.Y, monitorRect, scale))
                {
                    Show();
                }

                break;
        }
    }

    private void ArmAutoHide() => PInvoke.SetTimer(hwnd, AutoHideTimer, (uint)(AutoHideDelay * 1000), null);

    private void StartFade(double from, double to, int ms)
    {
        fadeFrom = from;
        fadeTo = to;
        fadeMs = ms;
        fadeStart = Environment.TickCount64;
        PInvoke.SetTimer(hwnd, FadeTimer, FrameMs, null);
        StepFade();
    }

    private void StepFade()
    {
        var t = Math.Clamp((Environment.TickCount64 - fadeStart) / (double)fadeMs, 0, 1);
        opacity = fadeFrom + ((fadeTo - fadeFrom) * t);
        Blit();
        if (t < 1)
        {
            return;
        }

        PInvoke.KillTimer(hwnd, FadeTimer);
        if (fadeTo <= 0)
        {
            // Hidden: ignore the mouse and watch the pointer for the edge reveal (no WH_MOUSE_LL hook).
            hidden = true;
            PInvoke.ShowWindow(hwnd, SHOW_WINDOW_CMD.SW_HIDE);
            PInvoke.SetTimer(hwnd, RevealTimer, RevealPollMs, null);
            Log.Ui.Debug($"edge tab hidden");
        }
    }

    private void ResolveMonitor(Dock? saved)
    {
        HMONITOR monitor = default;
        if (monitorDevice is not null)
        {
            monitor = FindMonitor(monitorDevice);
        }

        if (monitor == default)
        {
            // The saved monitor is gone, or nothing was saved: the monitor under the pointer.
            PInvoke.GetCursorPos(out var p);
            monitor = PInvoke.MonitorFromPoint(p, MONITOR_FROM_FLAGS.MONITOR_DEFAULTTONEAREST);
        }

        ReadMonitor(monitor);
        var maxOffset = (saved is Dock d && DockGeometry.IsVertical(d.Edge) ? workRect.Height : workRect.Width) / scale;
        dock = saved is Dock s ? s with { Offset = Math.Clamp(s.Offset, 0, maxOffset) } : DockGeometry.Default(workRect, scale);
    }

    private void UseMonitorAt(System.Drawing.Point p) => ReadMonitor(PInvoke.MonitorFromPoint(p, MONITOR_FROM_FLAGS.MONITOR_DEFAULTTONEAREST));

    private void ReadMonitor(HMONITOR monitor)
    {
        var info = new MONITORINFOEXW();
        info.monitorInfo.cbSize = (uint)sizeof(MONITORINFOEXW);
        PInvoke.GetMonitorInfo(monitor, (MONITORINFO*)&info);
        monitorDevice = info.szDevice.ToString();
        var m = info.monitorInfo.rcMonitor;
        var w = info.monitorInfo.rcWork;
        monitorRect = new PixelRect(m.left, m.top, m.right, m.bottom);
        workRect = new PixelRect(w.left, w.top, w.right, w.bottom);
        PInvoke.GetDpiForMonitor(monitor, MONITOR_DPI_TYPE.MDT_EFFECTIVE_DPI, out var dpiX, out _);
        scale = dpiX / 96.0;
    }

    private static HMONITOR FindMonitor(string device)
    {
        HMONITOR found = default;
        PInvoke.EnumDisplayMonitors(HDC.Null, (RECT?)null, (m, _, _, _) =>
        {
            var info = new MONITORINFOEXW();
            info.monitorInfo.cbSize = (uint)sizeof(MONITORINFOEXW);
            PInvoke.GetMonitorInfo(m, (MONITORINFO*)&info);
            if (info.szDevice.ToString() == device)
            {
                found = m;
                return false;
            }

            return true;
        }, default);
        return found;
    }

    private void Place()
    {
        var (w, h) = DockGeometry.TabSize(dock.Edge, scale);
        CurrentFrame = DockGeometry.Frame(dock, w, h, workRect, scale);
        Render();
    }

    private uint[]? pixels;

    private void Render()
    {
        var f = CurrentFrame;
        if (f.Width <= 0)
        {
            return;
        }

        pixels = TabRenderer.Render(f.Width, f.Height, dock.Edge, scale, IsLightTheme() ? TabPalette.Light : TabPalette.Dark, live);
        Blit();
    }

    /// <summary>UpdateLayeredWindow with the rendered pixels at the current frame and opacity.</summary>
    private void Blit()
    {
        if (pixels is not null && hwnd != HWND.Null)
        {
            UpdateLayered(hwnd, CurrentFrame, pixels, opacity);
        }
    }

    /// <summary>Pushes premultiplied BGRA <paramref name="pixels"/> of <paramref name="frame"/>'s size to a layered
    /// window at <paramref name="frame"/> with a constant opacity (the edge tab, the PasteMark disc).</summary>
    internal static void UpdateLayered(HWND hwnd, PixelRect f, uint[] pixels, double opacity)
    {
        if (f.Width <= 0 || pixels.Length < f.Width * f.Height)
        {
            return;
        }

        var screen = PInvoke.GetDC(HWND.Null);
        var memory = PInvoke.CreateCompatibleDC(screen);
        var bmi = new BITMAPINFO();
        bmi.bmiHeader.biSize = (uint)sizeof(BITMAPINFOHEADER);
        bmi.bmiHeader.biWidth = f.Width;
        bmi.bmiHeader.biHeight = -f.Height;
        bmi.bmiHeader.biPlanes = 1;
        bmi.bmiHeader.biBitCount = 32;
        bmi.bmiHeader.biCompression = 0; // BI_RGB
        void* bits;
        var bitmap = PInvoke.CreateDIBSection(memory, &bmi, DIB_USAGE.DIB_RGB_COLORS, &bits, HANDLE.Null, 0);
        pixels.AsSpan(0, f.Width * f.Height).CopyTo(new Span<uint>(bits, f.Width * f.Height));
        var old = PInvoke.SelectObject(memory, bitmap);

        var position = new System.Drawing.Point { X = f.Left, Y = f.Top };
        var size = new SIZE { cx = f.Width, cy = f.Height };
        var source = default(System.Drawing.Point);
        var blend = new BLENDFUNCTION
        {
            BlendOp = 0, // AC_SRC_OVER
            SourceConstantAlpha = (byte)Math.Round(Math.Clamp(opacity, 0, 1) * 255),
            AlphaFormat = 1, // AC_SRC_ALPHA
        };
        PInvoke.UpdateLayeredWindow(hwnd, screen, &position, &size, memory, &source, new COLORREF(0), &blend, UPDATE_LAYERED_WINDOW_FLAGS.ULW_ALPHA);

        PInvoke.SelectObject(memory, old);
        PInvoke.DeleteObject(bitmap);
        PInvoke.DeleteDC(memory);
        _ = PInvoke.ReleaseDC(HWND.Null, screen);
    }

    internal static bool IsLightTheme()
    {
        using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
        return key?.GetValue("AppsUseLightTheme") is not int v || v != 0;
    }
}
