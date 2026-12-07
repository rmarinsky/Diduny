using System.Runtime.InteropServices;
using Diduny.Win.Core.Logging;
using Diduny.Win.Core.PasteMark;
using Windows.Win32;
using Windows.Win32.Graphics.Gdi;
using Windows.Win32.System.Com;
using Windows.Win32.UI.Accessibility;
using Windows.Win32.UI.HiDpi;
using Windows.Win32.UI.WindowsAndMessaging;

namespace Diduny.Win.Native.Selection;

// Port of: AXCaretGeometry (Diduny/Features/PasteMark/AXCaretGeometry.swift). Spec 10 section 14.3: UI Automation
// TextPattern2 caret range → TextPattern selection → GetGUIThreadInfo caret → the focused edit's frame. Never reads
// the text itself. No Chromium tree switch (deferred, spec 10 section 0.2).
/// <summary>The caret of the focused element, physical pixels: the right edge of the character before it, 1 px wide.
/// Blocking; call on an MTA thread (the thread pool).</summary>
public sealed unsafe class CaretGeometry : ICaretGeometry
{
    /// <summary>Mac elementCaret: the line height of a caret made from the element frame, epx.</summary>
    private const double ElementLine = 22;

    /// <summary>Mac elementCaret: right of the leading edge of an empty field, epx.</summary>
    private const double EmptyFieldInset = 6;

    private static readonly Lazy<IUIAutomation> Automation = new(() => (IUIAutomation)new CUIAutomation());

    public CaretRect? Caret()
    {
        try
        {
            if (FocusedElement() is { } element)
            {
                if (TextCaret(element) is { } text)
                {
                    return Plausible(text);
                }

                if (ThreadCaret() is { } thread)
                {
                    return Plausible(thread);
                }

                return ElementCaret(element);
            }
        }
        catch (Exception ex) when (ex is COMException or InvalidCastException or NotImplementedException)
        {
            Log.Ui.Debug($"paste mark no UI Automation caret {Log.Error(ex)}");
        }

        return ThreadCaret() is { } caret ? Plausible(caret) : null;
    }

    /// <summary>The UI Automation focus, when it is in the window in front. Diduny's own no-activate panel can hold
    /// the UIA focus while another app has the keyboard; then the foreground thread's focus window is asked.</summary>
    private static IUIAutomationElement? FocusedElement()
    {
        var window = PInvoke.GetForegroundWindow();
        if (window.IsNull)
        {
            return null;
        }

        _ = PInvoke.GetWindowThreadProcessId(window, out var process);
        var focused = Automation.Value.GetFocusedElement();
        if (focused is not null && focused.CurrentProcessId == process)
        {
            return focused;
        }

        var info = new GUITHREADINFO { cbSize = (uint)sizeof(GUITHREADINFO) };
        var target = PInvoke.GetGUIThreadInfo(PInvoke.GetWindowThreadProcessId(window), ref info) && !info.hwndFocus.IsNull ? info.hwndFocus : window;
        return Automation.Value.ElementFromHandle(target);
    }

    /// <summary>The caret of the foreground thread, if that thread shows one (classic edit controls, Notepad).</summary>
    internal static CaretRect? ThreadCaret()
    {
        var window = PInvoke.GetForegroundWindow();
        if (window.IsNull)
        {
            return null;
        }

        var info = new GUITHREADINFO { cbSize = (uint)sizeof(GUITHREADINFO) };
        if (!PInvoke.GetGUIThreadInfo(PInvoke.GetWindowThreadProcessId(window), ref info) || info.hwndCaret.IsNull)
        {
            return null;
        }

        var c = info.rcCaret;
        var point = new System.Drawing.Point(c.left, c.top);
        return PInvoke.ClientToScreen(info.hwndCaret, ref point)
            ? new CaretRect(point.X, point.Y, Math.Max(1, c.right - c.left), c.bottom - c.top)
            : null;
    }

    /// <summary>The last rectangle of a GetBoundingRectangles SAFEARRAY (left, top, width, height per rectangle), or
    /// null when there is none. Destroys the array.</summary>
    internal static CaretRect? LastRectangle(SAFEARRAY* rects)
    {
        if (rects is null)
        {
            return null;
        }

        try
        {
            if (PInvoke.SafeArrayGetLBound(rects, 1, out var lower).Failed || PInvoke.SafeArrayGetUBound(rects, 1, out var upper).Failed)
            {
                return null;
            }

            var count = upper - lower + 1;
            if (count < 4 || PInvoke.SafeArrayAccessData(rects, out var data).Failed)
            {
                return null;
            }

            try
            {
                var last = new ReadOnlySpan<double>(data, count).Slice(((count / 4) - 1) * 4, 4);
                return last[2] <= 0 && last[3] <= 0 ? null : new CaretRect(last[0], last[1], last[2], last[3]);
            }
            finally
            {
                PInvoke.SafeArrayUnaccessData(rects);
            }
        }
        finally
        {
            PInvoke.SafeArrayDestroy(rects);
        }
    }

    /// <summary>TextPattern2 caret range, else the end of the TextPattern selection.</summary>
    private static CaretRect? TextCaret(IUIAutomationElement element)
    {
        if (element.GetCurrentPattern(UIA_PATTERN_ID.UIA_TextPattern2Id) is IUIAutomationTextPattern2 pattern2
            && pattern2.GetCaretRange(out _) is { } caretRange
            && CharacterBefore(caretRange) is { } fromCaret)
        {
            return fromCaret;
        }

        if (element.GetCurrentPattern(UIA_PATTERN_ID.UIA_TextPatternId) is IUIAutomationTextPattern pattern
            && pattern.GetSelection() is { Length: > 0 } ranges)
        {
            return CharacterBefore(ranges.GetElement(ranges.Length - 1));
        }

        return null;
    }

    /// <summary>The range's last rectangle; a degenerate range has none, so its start moves back one character.</summary>
    private static CaretRect? CharacterBefore(IUIAutomationTextRange range)
    {
        var rect = LastRectangle(range.GetBoundingRectangles());
        if (rect is null)
        {
            var before = range.Clone();
            if (before.MoveEndpointByUnit(TextPatternRangeEndpoint.TextPatternRangeEndpoint_Start, TextUnit.TextUnit_Character, -1) == 0)
            {
                return null;
            }

            rect = LastRectangle(before.GetBoundingRectangles());
        }

        return rect is { } r ? new CaretRect(r.Right, r.Y, 1, r.Height) : null;
    }

    /// <summary>Last resort: the focused edit or document itself. An empty field gets the logo at its leading edge, a
    /// field with text at its trailing bottom edge, where pasted text ends.</summary>
    private static CaretRect? ElementCaret(IUIAutomationElement element)
    {
        var type = element.CurrentControlType;
        if (type != UIA_CONTROLTYPE_ID.UIA_EditControlTypeId && type != UIA_CONTROLTYPE_ID.UIA_DocumentControlTypeId)
        {
            return null;
        }

        var frame = element.CurrentBoundingRectangle;
        if (frame.right <= frame.left || frame.bottom <= frame.top)
        {
            return null;
        }

        var scale = ScaleAt(frame.left, frame.top);
        var line = Math.Min(frame.bottom - frame.top, ElementLine * scale);
        var x = IsEmpty(element) ? frame.left + (EmptyFieldInset * scale) : frame.right - 1;
        return Plausible(new CaretRect(x, frame.bottom - line, 1, line));
    }

    /// <summary>The Mac uses the caret index (0 = empty); without a text pattern the field counts as empty, as there.
    /// The document range's ends are compared, so no text is read.</summary>
    private static bool IsEmpty(IUIAutomationElement element)
    {
        if (element.GetCurrentPattern(UIA_PATTERN_ID.UIA_TextPatternId) is not IUIAutomationTextPattern pattern)
        {
            return true;
        }

        var document = pattern.DocumentRange;
        return document.CompareEndpoints(TextPatternRangeEndpoint.TextPatternRangeEndpoint_Start, document, TextPatternRangeEndpoint.TextPatternRangeEndpoint_End) == 0;
    }

    /// <summary>PasteMarkPlan.plausibleCaretRect in epx of the caret's monitor.</summary>
    private static CaretRect? Plausible(CaretRect rect)
    {
        var scale = ScaleAt((int)rect.X, (int)rect.Y);
        return PasteMarkPlan.PlausibleCaretRect(rect.Scaled(1 / scale)) is null ? null : rect;
    }

    private static double ScaleAt(int x, int y)
    {
        var monitor = PInvoke.MonitorFromPoint(new System.Drawing.Point(x, y), MONITOR_FROM_FLAGS.MONITOR_DEFAULTTONEAREST);
        PInvoke.GetDpiForMonitor(monitor, MONITOR_DPI_TYPE.MDT_EFFECTIVE_DPI, out var dpi, out _);
        return dpi == 0 ? 1 : dpi / 96.0;
    }
}
