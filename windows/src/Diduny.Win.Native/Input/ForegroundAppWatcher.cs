using System.Collections.Frozen;
using Diduny.Win.Core.Logging;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.System.Threading;
using Windows.Win32.UI.Accessibility;

namespace Diduny.Win.Native.Input;

/// <summary>
/// Knows whether the app in front is on the pass-through list (spec 00-plan P2, "a list of apps that Diduny ignores").
/// A WinEvent hook (EVENT_SYSTEM_FOREGROUND) on its own thread reads the process file name of each new foreground
/// window and publishes one flag through <paramref name="publish"/>; the keyboard hook only reads that flag, so its
/// callback does no I/O. Process names are never logged.
/// </summary>
public sealed unsafe class ForegroundAppWatcher : IDisposable
{
    private readonly Action<bool> publish;
    private readonly Thread thread;
    private readonly ManualResetEventSlim started = new();
    private readonly WINEVENTPROC callback;
    private volatile FrozenSet<string> apps = FrozenSet<string>.Empty;
    private uint threadId;

    public ForegroundAppWatcher(Action<bool> publish)
    {
        this.publish = publish;
        callback = OnWinEvent;
        thread = new Thread(Run) { IsBackground = true, Name = "Diduny foreground watcher" };
    }

    public void Start()
    {
        thread.Start();
        started.Wait();
    }

    /// <summary>Replaces the list (lowercase file names, "winword.exe") and checks the app in front again.</summary>
    public void SetApps(IEnumerable<string> names)
    {
        apps = names.ToFrozenSet(StringComparer.OrdinalIgnoreCase);
        Log.Input.Info($"pass-through list count={apps.Count}");
        Evaluate(PInvoke.GetForegroundWindow());
    }

    /// <summary>P5: the file name of the foreground window's process, lowercase; null when unknown.</summary>
    public static string? ForegroundProcessFileName() => ProcessFileName((nint)PInvoke.GetForegroundWindow().Value);

    /// <summary>The file name of the process that owns <paramref name="hwnd"/>, lowercase; null when unknown.</summary>
    public static string? ProcessFileName(nint window)
    {
        var hwnd = new HWND(window);
        uint pid = 0;
        if (hwnd == default || PInvoke.GetWindowThreadProcessId(hwnd, &pid) == 0 || pid == 0)
        {
            return null;
        }

        var process = PInvoke.OpenProcess(PROCESS_ACCESS_RIGHTS.PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
        if (process == default)
        {
            return null;
        }

        try
        {
            var buffer = stackalloc char[1024];
            var size = 1024u;
            if (!PInvoke.QueryFullProcessImageName(process, PROCESS_NAME_FORMAT.PROCESS_NAME_WIN32, buffer, &size))
            {
                return null;
            }

            return Path.GetFileName(new string(buffer, 0, (int)size)).ToLowerInvariant();
        }
        finally
        {
            PInvoke.CloseHandle(process);
        }
    }

    private void Run()
    {
        threadId = PInvoke.GetCurrentThreadId();
        var hook = PInvoke.SetWinEventHook(
            PInvoke.EVENT_SYSTEM_FOREGROUND, PInvoke.EVENT_SYSTEM_FOREGROUND, default, callback, 0, 0, PInvoke.WINEVENT_OUTOFCONTEXT);
        if (hook.IsInvalid)
        {
            Log.Input.Warning($"foreground watcher unavailable");
        }

        started.Set();
        while (PInvoke.GetMessage(out var msg, default, 0, 0) > 0)
        {
            PInvoke.TranslateMessage(msg);
            PInvoke.DispatchMessage(msg);
        }

        if (!hook.IsInvalid)
        {
            hook.Dispose();
        }
    }

    private void OnWinEvent(HWINEVENTHOOK hook, uint winEvent, HWND hwnd, int idObject, int idChild, uint eventThread, uint eventTime) =>
        Evaluate(hwnd);

    private void Evaluate(HWND hwnd)
    {
        var list = apps;
        var on = list.Count > 0 && ProcessFileName((nint)hwnd.Value) is { } name && list.Contains(name);
        publish(on);
    }

    public void Dispose()
    {
        if (threadId != 0)
        {
            PInvoke.PostThreadMessage(threadId, PInvoke.WM_QUIT, default, default);
            thread.Join(TimeSpan.FromSeconds(2));
        }

        started.Dispose();
    }
}
