using System.Runtime.InteropServices;
using Diduny.Win.Core.Logging;
using Diduny.Win.Core.Meetings;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.System.Power;
using Windows.Win32.UI.WindowsAndMessaging;

namespace Diduny.Win.Native.Shell;

/// <summary>
/// Sleep and wake (spec 03 sections 2.4 and 3.6): <c>PowerRegisterSuspendResumeNotification(DEVICE_NOTIFY_CALLBACK)</c>,
/// which also fires on Modern Standby, plus <c>WM_POWERBROADCAST</c> on a hidden top-level window as a backup
/// (message-only windows get no broadcasts). <see cref="SuspendResumeGate"/> makes one Suspending per sleep and one
/// Resumed per wake. Suspending runs synchronously on the reporting thread, so Windows waits for the flush.
/// </summary>
public sealed unsafe class PowerEvents : IPowerEvents
{
    private static int windowCount;

    private readonly SuspendResumeGate gate = new();
    private readonly PDEVICE_NOTIFY_CALLBACK_ROUTINE callback;
    private readonly WNDPROC wndProc;
    private readonly Thread thread;
    private readonly ManualResetEventSlim started = new();
    private nint parameters;
    private void* registration;
    private uint threadId;

    public PowerEvents()
    {
        callback = OnPowerCallback;
        wndProc = WndProc;

        parameters = Marshal.AllocHGlobal(Marshal.SizeOf<DEVICE_NOTIFY_SUBSCRIBE_PARAMETERS>());
        Marshal.StructureToPtr(new DEVICE_NOTIFY_SUBSCRIBE_PARAMETERS { Callback = callback }, parameters, false);
        void* handle;
        var error = PInvoke.PowerRegisterSuspendResumeNotification(REGISTER_NOTIFICATION_FLAGS.DEVICE_NOTIFY_CALLBACK, (HANDLE)parameters, &handle);
        if (error == WIN32_ERROR.ERROR_SUCCESS)
        {
            registration = handle;
        }
        else
        {
            Log.App.Warning($"power callback unavailable {(uint)error}");
        }

        thread = new Thread(Run) { IsBackground = true, Name = "Diduny power events" };
        thread.Start();
        started.Wait();
    }

    public event Action? Suspending;

    public event Action? Resumed;

    /// <summary>P7 B: the session was locked (WTS_SESSION_LOCK). Raised on the power thread.</summary>
    public event Action? SessionLocked;

    /// <summary>P7 B: the session was unlocked (WTS_SESSION_UNLOCK). Raised on the power thread.</summary>
    public event Action? SessionUnlocked;

    /// <summary>The hidden window that gets <c>WM_POWERBROADCAST</c>.</summary>
    internal nint WindowHandle => (nint)Window.Value;

    private HWND Window { get; set; }

    public void Dispose()
    {
        if (registration is not null)
        {
            PInvoke.PowerUnregisterSuspendResumeNotification((HPOWERNOTIFY)(nint)registration);
            registration = null;
        }

        if (threadId != 0)
        {
            PInvoke.PostThreadMessage(threadId, PInvoke.WM_QUIT, default, default);
            thread.Join(TimeSpan.FromSeconds(2));
            threadId = 0;
        }

        if (parameters != 0)
        {
            Marshal.FreeHGlobal(parameters);
            parameters = 0;
        }

        started.Dispose();
    }

    /// <summary>One report from either path: <c>PBT_APMSUSPEND</c>, <c>PBT_APMRESUMEAUTOMATIC</c> or <c>PBT_APMRESUMESUSPEND</c>.</summary>
    internal void Report(uint type, string path)
    {
        if (type == PInvoke.PBT_APMSUSPEND)
        {
            if (gate.Suspend(() => Raise(Suspending)))
            {
                Log.App.Info($"power suspend via {Log.Public(path)}");
            }
        }
        else if (type is PInvoke.PBT_APMRESUMEAUTOMATIC or PInvoke.PBT_APMRESUMESUSPEND)
        {
            if (gate.Resume(() => Raise(Resumed)))
            {
                Log.App.Info($"power resume via {Log.Public(path)}");
            }
        }
    }

    /// <summary>One <c>WM_WTSSESSION_CHANGE</c> code: <c>WTS_SESSION_LOCK</c> (7) or <c>WTS_SESSION_UNLOCK</c> (8).</summary>
    internal void ReportSession(uint code)
    {
        const uint WtsSessionLock = 0x7;
        const uint WtsSessionUnlock = 0x8;
        if (code == WtsSessionLock)
        {
            Log.App.Info($"session locked");
            Raise(SessionLocked);
        }
        else if (code == WtsSessionUnlock)
        {
            Log.App.Info($"session unlocked");
            Raise(SessionUnlocked);
        }
    }

    private static void Raise(Action? handler)
    {
        try
        {
            handler?.Invoke();
        }
        catch (Exception ex)
        {
            // A failing handler must not take down the power thread.
            Log.App.Error($"power handler failed {Log.Error(ex)}");
        }
    }

    private uint OnPowerCallback(void* context, uint type, void* setting)
    {
        Report(type, "callback");
        return 0;
    }

    private LRESULT WndProc(HWND hwnd, uint msg, WPARAM wParam, LPARAM lParam)
    {
        if (msg == PInvoke.WM_POWERBROADCAST)
        {
            Report((uint)wParam.Value, "window");
            return new LRESULT(1);
        }

        // P7 B: lock pauses the calendar reminders; unlock offers them again (spec 12 section 4.1).
        if (msg == PInvoke.WM_WTSSESSION_CHANGE)
        {
            ReportSession((uint)wParam.Value);
            return default;
        }

        return PInvoke.DefWindowProc(hwnd, msg, wParam, lParam);
    }

    private void Run()
    {
        threadId = PInvoke.GetCurrentThreadId();
        var className = "DidunyPowerEvents" + Interlocked.Increment(ref windowCount);
        fixed (char* name = className)
        {
            var wc = new WNDCLASSEXW
            {
                cbSize = (uint)Marshal.SizeOf<WNDCLASSEXW>(),
                lpfnWndProc = wndProc,
                hInstance = (HINSTANCE)PInvoke.GetModuleHandle((string?)null).DangerousGetHandle(),
                lpszClassName = name,
            };
            PInvoke.RegisterClassEx(wc);
            // A hidden top-level tool window: never shown, never in the taskbar.
            Window = PInvoke.CreateWindowEx(WINDOW_EX_STYLE.WS_EX_TOOLWINDOW, className, string.Empty, 0, 0, 0, 0, 0, HWND.Null, null, null, null);
        }

        if (Window.IsNull)
        {
            Log.App.Warning($"power window unavailable {Marshal.GetLastPInvokeError()}");
        }

        // P7 B: session lock and unlock (NOTIFY_FOR_THIS_SESSION).
        var sessionNotifications = !Window.IsNull && PInvoke.WTSRegisterSessionNotification(Window, 0);
        started.Set();
        while (PInvoke.GetMessage(out var msg, HWND.Null, 0, 0) > 0)
        {
            PInvoke.TranslateMessage(msg);
            PInvoke.DispatchMessage(msg);
        }

        if (sessionNotifications)
        {
            PInvoke.WTSUnRegisterSessionNotification(Window);
        }

        if (!Window.IsNull)
        {
            PInvoke.DestroyWindow(Window);
        }
    }
}
