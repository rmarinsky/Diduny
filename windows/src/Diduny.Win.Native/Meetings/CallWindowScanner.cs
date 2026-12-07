using Diduny.Win.Core.Meetings.Detection;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.Graphics.Dwm;

namespace Diduny.Win.Native.Meetings;

// Port of: MeetingJoinMonitor.readMeetingWindows (Diduny/Core/Services/MeetingJoinMonitor.swift): ScreenCaptureKit
// window titles become EnumWindows titles (no permission needed on Windows, OPEN-QUESTION Q43).
/// <summary>
/// Visible, non-cloaked top-level windows with a title that belong to a supported app (spec 11 section 7.2). EnumWindows
/// lists them in z-order, top first; the call window highest in that order is the foreground one (Mac
/// <c>frontmostCallWindowID</c>). Titles stay in memory and are never logged.
/// </summary>
internal static unsafe class CallWindowScanner
{
    public static IReadOnlyList<CallWindow> Scan(ProcessTable processes)
    {
        var candidates = new List<(nint Id, string Image, string Title)>();
        PInvoke.EnumWindows(
            (hwnd, _) =>
            {
                if (Candidate(hwnd, processes) is { } candidate)
                {
                    candidates.Add(candidate);
                }

                return true;
            },
            default);

        var callIds = candidates.Where(c => CallSignals.IsCallWindow(c.Image, c.Title)).Select(c => c.Id);
        var frontmost = CallSignals.FrontmostCallWindowId(callIds, candidates.Select(c => c.Id));
        return candidates.Select(c => new CallWindow(c.Image, c.Title, c.Id == frontmost)).ToList();
    }

    private static (nint Id, string Image, string Title)? Candidate(HWND hwnd, ProcessTable processes)
    {
        if (!PInvoke.IsWindowVisible(hwnd) || IsCloaked(hwnd))
        {
            return null;
        }

        uint pid = 0;
        if (PInvoke.GetWindowThreadProcessId(hwnd, &pid) == 0 || processes.ClientImage(pid) is not { } image || !CallApps.IsSupported(image))
        {
            return null;
        }

        var length = PInvoke.GetWindowTextLength(hwnd);
        if (length <= 0)
        {
            return null;
        }

        var buffer = new char[length + 1];
        fixed (char* p = buffer)
        {
            var read = PInvoke.GetWindowText(hwnd, p, buffer.Length);
            return read <= 0 ? null : ((nint)hwnd.Value, image, new string(p, 0, read));
        }
    }

    private static bool IsCloaked(HWND hwnd)
    {
        uint cloaked = 0;
        return PInvoke.DwmGetWindowAttribute(hwnd, DWMWINDOWATTRIBUTE.DWMWA_CLOAKED, &cloaked, sizeof(uint)).Succeeded && cloaked != 0;
    }
}
