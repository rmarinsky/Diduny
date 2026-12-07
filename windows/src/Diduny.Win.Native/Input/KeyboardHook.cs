using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Diduny.Win.Core.Logging;
using Diduny.Win.Core.Time;
using Diduny.Win.Native.Input.Typing;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.UI.Input;
using Windows.Win32.UI.Input.KeyboardAndMouse;
using Windows.Win32.UI.WindowsAndMessaging;

namespace Diduny.Win.Native.Input;

/// <summary>
/// The one WH_KEYBOARD_LL hook, on its own thread with its own message loop (spec 01 section 3.1).
/// The callback only builds a <see cref="RawKeyEvent"/>, asks the engine whether to swallow, and returns.
/// Timers (hold delay, tap window, Esc window) are a tiny deadline list on the same loop, so the gesture state
/// stays on one thread with no locks. Menu-mask and replay injections run after the callback returns.
/// A raw-input watchdog re-installs the hook when Windows silently removed it (LowLevelHooksTimeout).
/// </summary>
public sealed unsafe class KeyboardHook : IDisposable, IGestureOutput, IDelayScheduler
{
    private const uint WakeMessage = PInvoke.WM_APP + 1;
    private const double WatchdogInterval = 1.0;
    private const double ReinstallCooldown = 10.0;

    private readonly Action<GestureEvent> postToApp;
    private readonly ConcurrentQueue<Action> invokeQueue = new();
    private readonly List<TimerWork> timers = [];
    private readonly List<Action> afterCallback = [];
    private readonly Thread thread;
    private readonly ManualResetEventSlim started = new();
    private readonly HOOKPROC hookProc;
    private readonly WNDPROC wndProc;

    private uint threadId;
    private UnhookWindowsHookExSafeHandle? hook;
    private HWND watchdogWindow;
    private long hookEvents;
    private long rawEvents;
    private long hookEventsAtCheck;
    private long rawEventsAtCheck;
    private double lastReinstall = double.NegativeInfinity;
    private volatile bool stopping;
    private volatile Action<bool>? typingObserver;
    private volatile TypingKeySource? typingKeys;
    private bool ctrlHeld;

    public KeyboardHook(Action<GestureEvent> postToApp, Func<KeyboardHook, KeyboardGestureEngine> makeEngine)
    {
        this.postToApp = postToApp;
        hookProc = HookCallback;
        wndProc = WatchdogWndProc;
        Engine = makeEngine(this);
        thread = new Thread(Run) { IsBackground = true, Name = "Diduny keyboard hook", Priority = ThreadPriority.AboveNormal };
    }

    public KeyboardGestureEngine Engine { get; }

    /// <summary>PasteMark (spec 10 section 14.3): set while the mark shows. Called on the hook thread for a
    /// non-injected key-down that is not a modifier, with whether Ctrl is held. It must only post; null stops it.</summary>
    public Action<bool>? TypingObserver
    {
        get => typingObserver;
        set => typingObserver = value;
    }

    /// <summary>P8 S3: the typing engine's part of the callback (spec 13 section 2.1); null while the engine is off.</summary>
    public TypingKeySource? TypingKeys
    {
        get => typingKeys;
        set => typingKeys = value;
    }

    /// <summary>P8 S3: <c>hook_ms</c>, how long each callback took (spec 13 section 2.1).</summary>
    public HookLatencyHistogram HookLatency { get; } = new();

    /// <summary>Count of hook re-installs after Windows removed the hook.</summary>
    public int ReinstallCount { get; private set; }

    public void Start()
    {
        thread.Start();
        started.Wait();
    }

    /// <summary>Run <paramref name="action"/> on the hook thread (engine config, recording state).</summary>
    public void Invoke(Action action)
    {
        invokeQueue.Enqueue(action);
        PInvoke.PostThreadMessage(threadId, WakeMessage, default, default);
    }

    // IGestureOutput
    void IGestureOutput.Post(GestureEvent gesture) => postToApp(gesture);

    void IGestureOutput.SendMenuMask() => afterCallback.Add(() => InputInjector.SendMenuMask());

    void IGestureOutput.Replay(IReadOnlyList<RawKeyEvent> keys) => afterCallback.Add(() => InputInjector.Replay(keys));

    // IDelayScheduler (hook thread only)
    public IScheduledWork Schedule(double delaySeconds, Action work)
    {
        var timer = new TimerWork(SystemClock.Instance.Now + delaySeconds, work);
        timers.Add(timer);
        return timer;
    }

    private void Run()
    {
        threadId = PInvoke.GetCurrentThreadId();
        // Make the message queue exist before anyone posts to it.
        PInvoke.PeekMessage(out _, default, 0, 0, PEEK_MESSAGE_REMOVE_TYPE.PM_NOREMOVE);
        InstallHook();
        CreateWatchdog();
        Schedule(WatchdogInterval, Watchdog);
        started.Set();

        while (!stopping)
        {
            var timeout = NextTimeoutMilliseconds();
            PInvoke.MsgWaitForMultipleObjectsEx(0, null, timeout, QUEUE_STATUS_FLAGS.QS_ALLINPUT, MSG_WAIT_FOR_MULTIPLE_OBJECTS_EX_FLAGS.MWMO_INPUTAVAILABLE);

            while (PInvoke.PeekMessage(out var msg, default, 0, 0, PEEK_MESSAGE_REMOVE_TYPE.PM_REMOVE))
            {
                if (msg.message == PInvoke.WM_QUIT)
                {
                    stopping = true;
                    break;
                }

                PInvoke.TranslateMessage(msg);
                PInvoke.DispatchMessage(msg);
                RunAfterCallback();
            }

            while (invokeQueue.TryDequeue(out var action))
            {
                Guard(action);
            }

            RunDueTimers();
            RunAfterCallback();
        }

        hook?.Dispose();
        if (watchdogWindow != default)
        {
            PInvoke.DestroyWindow(watchdogWindow);
        }
    }

    private uint NextTimeoutMilliseconds()
    {
        if (timers.Count == 0)
        {
            return 1000;
        }

        var next = timers.Min(t => t.Deadline);
        var ms = (next - SystemClock.Instance.Now) * 1000;
        return ms <= 0 ? 0 : (uint)Math.Ceiling(ms);
    }

    private void RunDueTimers()
    {
        var now = SystemClock.Instance.Now;
        for (var i = 0; i < timers.Count;)
        {
            var t = timers[i];
            if (t.Cancelled)
            {
                timers.RemoveAt(i);
                continue;
            }

            if (t.Deadline <= now)
            {
                timers.RemoveAt(i);
                Guard(t.Work);
                continue;
            }

            i++;
        }
    }

    private void RunAfterCallback()
    {
        if (afterCallback.Count == 0)
        {
            return;
        }

        var work = afterCallback.ToArray();
        afterCallback.Clear();
        foreach (var w in work)
        {
            Guard(w);
        }
    }

    private static void Guard(Action action)
    {
        try
        {
            action();
        }
        catch (Exception ex)
        {
            Log.Input.Error($"hook thread work failed {Log.Error(ex)}");
        }
    }

    private void InstallHook()
    {
        hook?.Dispose();
        hook = PInvoke.SetWindowsHookEx(WINDOWS_HOOK_ID.WH_KEYBOARD_LL, hookProc, PInvoke.GetModuleHandle((string?)null), 0);
        if (hook.IsInvalid)
        {
            Log.Input.Error($"SetWindowsHookEx failed {Marshal.GetLastPInvokeError()}");
        }
        else
        {
            Log.Input.Info($"keyboard hook installed");
        }
    }

    private LRESULT HookCallback(int nCode, WPARAM wParam, LPARAM lParam)
    {
        var startTicks = Stopwatch.GetTimestamp();
        var result = HookCallbackCore(nCode, wParam, lParam);
        HookLatency.Record(Stopwatch.GetTimestamp() - startTicks);
        return result;
    }

    private LRESULT HookCallbackCore(int nCode, WPARAM wParam, LPARAM lParam)
    {
        if (nCode >= 0)
        {
            hookEvents++;
            var data = (KBDLLHOOKSTRUCT*)lParam.Value;
            var flags = data->flags;
            var e = new RawKeyEvent(
                data->vkCode,
                data->scanCode,
                IsDown: (flags & KBDLLHOOKSTRUCT_FLAGS.LLKHF_UP) == 0,
                IsExtended: (flags & KBDLLHOOKSTRUCT_FLAGS.LLKHF_EXTENDED) != 0,
                IsInjected: (flags & KBDLLHOOKSTRUCT_FLAGS.LLKHF_INJECTED) != 0,
                ExtraInfo: data->dwExtraInfo,
                // The callback runs at once, so the current tick is the event time on the scheduler's clock
                // (KBDLLHOOKSTRUCT.time is a 32-bit tick that wraps).
                Time: SystemClock.Instance.Now);
            ObserveTyping(e);

            bool swallow;
            try
            {
                swallow = Engine.Process(e);
            }
            catch (Exception ex)
            {
                // Never let a bug eat the user's keys.
                Log.Input.Error($"gesture engine failed {Log.Error(ex)}");
                swallow = false;
            }

            swallow = typingKeys?.OnKey(e, swallow) ?? swallow;
            if (swallow)
            {
                return new LRESULT(1);
            }
        }

        return PInvoke.CallNextHookEx(null, nCode, wParam, lParam);
    }

    /// <summary>In-memory only: tracks Ctrl (not the synthetic AltGr Ctrl) and reports other real key-downs.</summary>
    private void ObserveTyping(RawKeyEvent e)
    {
        if (e.IsInjected)
        {
            return;
        }

        switch (e.VirtualKey)
        {
            case VirtualKeys.Control or VirtualKeys.LeftControl or VirtualKeys.RightControl:
                if ((e.ScanCode & 0x200) == 0)
                {
                    ctrlHeld = e.IsDown;
                }

                return;
            case VirtualKeys.Shift or VirtualKeys.LeftShift or VirtualKeys.RightShift or VirtualKeys.Menu
                or VirtualKeys.LeftMenu or VirtualKeys.RightMenu or VirtualKeys.LeftWin or VirtualKeys.RightWin:
                return;
        }

        if (e.IsDown)
        {
            typingObserver?.Invoke(ctrlHeld);
        }
    }

    private void CreateWatchdog()
    {
        fixed (char* className = "DidunyHookWatchdog")
        {
            var wc = new WNDCLASSEXW
            {
                cbSize = (uint)Marshal.SizeOf<WNDCLASSEXW>(),
                lpfnWndProc = wndProc,
                hInstance = (HINSTANCE)PInvoke.GetModuleHandle((string?)null).DangerousGetHandle(),
                lpszClassName = className,
            };
            PInvoke.RegisterClassEx(wc);
            watchdogWindow = PInvoke.CreateWindowEx(0, "DidunyHookWatchdog", "", 0, 0, 0, 0, 0, HWND.HWND_MESSAGE, null, null, null);
        }

        var device = new RAWINPUTDEVICE
        {
            usUsagePage = 0x01,
            usUsage = 0x06,
            dwFlags = RAWINPUTDEVICE_FLAGS.RIDEV_INPUTSINK,
            hwndTarget = watchdogWindow,
        };
        if (!PInvoke.RegisterRawInputDevices([device], (uint)sizeof(RAWINPUTDEVICE)))
        {
            Log.Input.Warning($"raw input watchdog unavailable {Marshal.GetLastPInvokeError()}");
        }
    }

    private LRESULT WatchdogWndProc(HWND hwnd, uint msg, WPARAM wParam, LPARAM lParam)
    {
        if (msg == PInvoke.WM_INPUT)
        {
            rawEvents++;
        }

        return PInvoke.DefWindowProc(hwnd, msg, wParam, lParam);
    }

    /// <summary>Raw input saw keys but the hook saw none since the last check: Windows removed the hook.</summary>
    private void Watchdog()
    {
        var now = SystemClock.Instance.Now;
        var rawMoved = rawEvents != rawEventsAtCheck;
        var hookMoved = hookEvents != hookEventsAtCheck;
        if (rawMoved && !hookMoved && now - lastReinstall >= ReinstallCooldown)
        {
            lastReinstall = now;
            ReinstallCount++;
            Log.Input.Warning($"keyboard hook looks removed - reinstalling (count {ReinstallCount})");
            InstallHook();
        }

        rawEventsAtCheck = rawEvents;
        hookEventsAtCheck = hookEvents;
        if (!stopping)
        {
            Schedule(WatchdogInterval, Watchdog);
        }
    }

    public void Dispose()
    {
        if (threadId != 0)
        {
            stopping = true;
            PInvoke.PostThreadMessage(threadId, PInvoke.WM_QUIT, default, default);
            thread.Join(TimeSpan.FromSeconds(2));
        }

        started.Dispose();
    }

    private sealed class TimerWork(double deadline, Action work) : IScheduledWork
    {
        public double Deadline { get; } = deadline;

        public Action Work { get; } = work;

        public bool Cancelled { get; private set; }

        public void Cancel() => Cancelled = true;
    }

    [Conditional("DEBUG")]
    internal void AssertOnHookThread() => Debug.Assert(PInvoke.GetCurrentThreadId() == threadId);
}
