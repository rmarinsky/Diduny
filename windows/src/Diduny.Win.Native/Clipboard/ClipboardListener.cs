using System.Runtime.InteropServices;
using Diduny.Win.Core.Clipboard;
using Diduny.Win.Core.Logging;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.UI.WindowsAndMessaging;

namespace Diduny.Win.Native.Clipboard;

/// <summary>
/// The clipboard change signal of the history (spec 10 section 15.1, new for Windows): <c>AddClipboardFormatListener</c>
/// on a message-only window on its own thread. <c>WM_CLIPBOARDUPDATE</c> bursts are coalesced for 100 ms, then
/// <paramref name="changed"/> runs once on a pool thread, where the content is read. Start and stop follow "Keep the
/// clipboard for" (Never removes the listener). Never reads or logs the content itself.
/// </summary>
public sealed unsafe class ClipboardListener(Action changed) : IDisposable
{
    public static readonly TimeSpan CoalesceDelay = TimeSpan.FromMilliseconds(100);

    private static int windowCount;

    private readonly Timer coalesce = new(_ => changed(), null, Timeout.Infinite, Timeout.Infinite);
    private WNDPROC? wndProc;
    private Thread? thread;
    private uint threadId;

    public bool IsRunning => thread is not null;

    public void Start()
    {
        if (thread is not null)
        {
            return;
        }

        using var started = new ManualResetEventSlim();
        wndProc = WndProc;
        thread = new Thread(() => Run(started)) { IsBackground = true, Name = "Diduny clipboard listener" };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        started.Wait();
    }

    public void Stop()
    {
        if (thread is null)
        {
            return;
        }

        PInvoke.PostThreadMessage(threadId, PInvoke.WM_QUIT, default, default);
        thread.Join(TimeSpan.FromSeconds(2));
        thread = null;
        coalesce.Change(Timeout.Infinite, Timeout.Infinite);
        Log.Clipboard.Info($"listener stopped");
    }

    private LRESULT WndProc(HWND hwnd, uint msg, WPARAM wParam, LPARAM lParam)
    {
        if (msg == PInvoke.WM_CLIPBOARDUPDATE)
        {
            coalesce.Change(CoalesceDelay, Timeout.InfiniteTimeSpan);
            return new LRESULT(0);
        }

        return PInvoke.DefWindowProc(hwnd, msg, wParam, lParam);
    }

    private void Run(ManualResetEventSlim started)
    {
        threadId = PInvoke.GetCurrentThreadId();
        var className = "DidunyClipboardListener" + Interlocked.Increment(ref windowCount);
        HWND window;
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
            window = PInvoke.CreateWindowEx(0, className, string.Empty, 0, 0, 0, 0, 0, HWND.HWND_MESSAGE, null, null, null);
        }

        var listening = !window.IsNull && PInvoke.AddClipboardFormatListener(window);
        Log.Clipboard.Info($"listener started ok={listening}");
        started.Set();
        while (PInvoke.GetMessage(out var msg, HWND.Null, 0, 0) > 0)
        {
            PInvoke.TranslateMessage(msg);
            PInvoke.DispatchMessage(msg);
        }

        if (!window.IsNull)
        {
            PInvoke.RemoveClipboardFormatListener(window);
            PInvoke.DestroyWindow(window);
        }
    }

    public void Dispose()
    {
        Stop();
        coalesce.Dispose();
    }
}

/// <summary>
/// Diduny's own clipboard round trips (selection capture, paste over the selection, snapshot restore, palette pick):
/// the history records nothing while one runs (Mac <c>ClipboardHistoryService.suspend/resume</c>). The app attaches its
/// history service at start; with none attached a pause does nothing.
/// </summary>
public static class ClipboardCapturePause
{
    private static volatile ClipboardHistoryService? history;

    public static void Attach(ClipboardHistoryService? service) => history = service;

    /// <summary>Suspends capture until the result is disposed.</summary>
    public static IDisposable Begin()
    {
        var service = history;
        service?.Suspend();
        return new Scope(service);
    }

    private sealed class Scope(ClipboardHistoryService? service) : IDisposable
    {
        private int disposed;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref disposed, 1) == 0)
            {
                service?.Resume();
            }
        }
    }
}
