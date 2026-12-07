using System.Runtime.InteropServices;
using Diduny.Win.Core.Logging;
using Diduny.Win.Core.Time;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.UI.WindowsAndMessaging;

namespace Diduny.Win.Native.Input.Typing;

/// <summary>
/// Spec 13 section 6.5: a WH_MOUSE_LL hook on the keyboard hook's thread (its message loop serves both), button-down
/// only, the same budget as the keyboard callback: it copies the point into the ring and returns. Install and remove it
/// on that thread (<see cref="KeyboardHook.Invoke"/>); it lives only while the typing engine runs.
/// </summary>
public sealed unsafe class MouseHook : IDisposable
{
    private readonly TypingKeySource source;
    private readonly HOOKPROC proc;
    private UnhookWindowsHookExSafeHandle? hook;

    public MouseHook(TypingKeySource source)
    {
        this.source = source;
        proc = Callback;
    }

    public bool IsInstalled => hook is { IsInvalid: false };

    /// <summary>On the hook thread.</summary>
    public void Install()
    {
        if (IsInstalled)
        {
            return;
        }

        hook = PInvoke.SetWindowsHookEx(WINDOWS_HOOK_ID.WH_MOUSE_LL, proc, PInvoke.GetModuleHandle((string?)null), 0);
        if (hook.IsInvalid)
        {
            Log.Input.Error($"mouse hook install failed {Marshal.GetLastPInvokeError()}");
        }
    }

    /// <summary>On the hook thread.</summary>
    public void Uninstall()
    {
        hook?.Dispose();
        hook = null;
    }

    private LRESULT Callback(int nCode, WPARAM wParam, LPARAM lParam)
    {
        if (nCode >= 0)
        {
            var message = (uint)wParam.Value;
            if (message is PInvoke.WM_LBUTTONDOWN or PInvoke.WM_RBUTTONDOWN or PInvoke.WM_MBUTTONDOWN or PInvoke.WM_XBUTTONDOWN)
            {
                var data = (MSLLHOOKSTRUCT*)lParam.Value;
                source.OnMouseDown(data->pt.X, data->pt.Y, SystemClock.Instance.Now);
            }
        }

        return PInvoke.CallNextHookEx(null, nCode, wParam, lParam);
    }

    public void Dispose() => Uninstall();
}
