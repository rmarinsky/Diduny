using Diduny.Win.Native.Clipboard;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.UI.WindowsAndMessaging;

namespace Diduny.Win.Native.Input.Typing;

/// <summary>
/// Spec 13 section 6.9: is a process above Diduny's integrity level (UIPI: SendInput and UI Automation do not reach it).
/// Uses the token integrity level, the same rule as the paste (<see cref="PasteService.CanSendInputTo"/>); a token that
/// cannot be read counts as higher. Cached per process id; worker thread only.
/// </summary>
public sealed class ElevationCheck
{
    private const int CacheLimit = 256;
    private readonly Dictionary<uint, bool> cache = [];
    private readonly uint? own = PasteService.IntegrityLevelOf((uint)Environment.ProcessId);

    public bool IsAboveUs(uint processId)
    {
        if (processId == 0)
        {
            return false;
        }

        if (cache.TryGetValue(processId, out var above))
        {
            return above;
        }

        var level = PasteService.IntegrityLevelOf(processId);
        above = level is not uint target || own is not uint mine || target > mine;
        if (cache.Count >= CacheLimit)
        {
            cache.Clear();
        }

        cache[processId] = above;
        return above;
    }
}

/// <summary>
/// Spec 13 section 6.8: the engine stays idle while an IME types. An IME layout (HKL high word 0xE0xx), or an open IME on
/// the window (IMC_GETOPENSTATUS sent to its default IME window, 50 ms budget). Checked at most every 250 ms per window.
/// [unverified across TSF-only apps]
/// </summary>
public sealed class ImeState
{
    private const uint WmImeControl = 0x0283;
    private const nuint ImcGetOpenStatus = 0x0005;
    private const double RecheckSeconds = 0.25;

    private nint cachedWindow;
    private double cachedAt = double.NegativeInfinity;
    private bool cachedOpen;

    /// <summary>The HKL's device half is 0xE0xx: an IMM IME layout.</summary>
    public static bool IsImeLayout(nint layout) => (((ulong)layout >> 16) & 0xF000) == 0xE000;

    public bool IsActive(nint layout, nint window, double now)
    {
        if (IsImeLayout(layout))
        {
            return true;
        }

        if (!IsImeLanguage(layout))
        {
            return false;
        }

        if (window != cachedWindow || now - cachedAt >= RecheckSeconds)
        {
            cachedWindow = window;
            cachedAt = now;
            cachedOpen = IsOpen(window);
        }

        return cachedOpen;
    }

    /// <summary>Japanese, Chinese and Korean: the languages whose TSF IMEs keep a normal-looking HKL.</summary>
    public static bool IsImeLanguage(nint layout) => (ushort)((ulong)layout & 0x3FF) is 0x11 or 0x04 or 0x12;

    private static unsafe bool IsOpen(nint window)
    {
        var imeWindow = PInvoke.ImmGetDefaultIMEWnd(new HWND((void*)window));
        if (imeWindow.IsNull)
        {
            return false;
        }

        nuint result = 0;
        var ok = PInvoke.SendMessageTimeout(
            imeWindow, WmImeControl, new WPARAM(ImcGetOpenStatus), default,
            SEND_MESSAGE_TIMEOUT_FLAGS.SMTO_ABORTIFHUNG | SEND_MESSAGE_TIMEOUT_FLAGS.SMTO_BLOCK, 50, &result);
        return ok != 0 && result != 0;
    }
}

/// <summary>The production <see cref="ITypingContextProbe"/>. Worker thread only.</summary>
public sealed class WindowsTypingContext : ITypingContextProbe
{
    private const int CacheLimit = 256;
    private readonly ElevationCheck elevation = new();
    private readonly ImeState ime = new();
    private readonly Dictionary<uint, string?> images = [];

    public unsafe (uint ProcessId, string? ImageName, bool Elevated) Describe(nint window)
    {
        uint pid = 0;
        if (window == 0 || PInvoke.GetWindowThreadProcessId(new HWND((void*)window), &pid) == 0 || pid == 0)
        {
            return (0, null, false);
        }

        if (!images.TryGetValue(pid, out var image))
        {
            image = ForegroundAppWatcher.ProcessFileName(window);
            if (images.Count >= CacheLimit)
            {
                images.Clear();
            }

            images[pid] = image;
        }

        return (pid, image, elevation.IsAboveUs(pid));
    }

    public bool ImeActive(nint layout, nint window) => ime.IsActive(layout, window, Environment.TickCount64 / 1000.0);
}
