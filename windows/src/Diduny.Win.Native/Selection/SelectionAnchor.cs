using System.Runtime.InteropServices;
using Diduny.Win.Core.InplaceTranslation;
using Diduny.Win.Core.Logging;
using Windows.Win32;
using Windows.Win32.System.Com;
using Windows.Win32.UI.Accessibility;

namespace Diduny.Win.Native.Selection;

// Port of: InplaceTranslationAnchor.selectionEndRect (Diduny/Features/InplaceTranslation/InplaceTranslationAnchor.swift).
// Spec 02 section 3.2: UI Automation TextPattern selection bounds (last rectangle) → the GetGUIThreadInfo caret → the
// mouse (null). Off the UI thread, 200 ms cap. Never reads the text itself.
/// <summary>Where the in-place badge goes: the end of the selection in the window in front, in physical pixels.</summary>
public static class SelectionAnchor
{
    /// <summary>Spec 02 §3.2 [unverified cap value]; the Mac runs the lookup detached with no cap.</summary>
    public static readonly TimeSpan LookupLimit = TimeSpan.FromMilliseconds(200);

    /// <summary>The selection end, else the caret, else null (the caller keeps the mouse). Returns within about 200 ms.</summary>
    public static async Task<ScreenPoint?> FindAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            // A slow UI Automation provider keeps its worker thread; the badge does not wait for it.
            if (await Task.Run(SelectionEnd, cancellationToken).WaitAsync(LookupLimit, cancellationToken).ConfigureAwait(false) is { } end)
            {
                return end;
            }
        }
        catch (TimeoutException)
        {
            Log.Ui.Info($"[InplaceTranslation] selection bounds timed out");
        }

        return Caret();
    }

    /// <summary>The right-top corner of the last bounding rectangle of the focused element's selection.</summary>
    internal static unsafe ScreenPoint? SelectionEnd()
    {
        try
        {
            var automation = (IUIAutomation)new CUIAutomation();
            var element = automation.GetFocusedElement();
            if (element?.GetCurrentPattern(UIA_PATTERN_ID.UIA_TextPatternId) is not IUIAutomationTextPattern pattern)
            {
                return null;
            }

            var ranges = pattern.GetSelection();
            if (ranges is null || ranges.Length == 0)
            {
                return null;
            }

            var rects = ranges.GetElement(ranges.Length - 1).GetBoundingRectangles();
            return rects is null ? null : LastRectangleEnd(rects);
        }
        catch (Exception ex) when (ex is COMException or InvalidCastException or NotImplementedException)
        {
            Log.Ui.Info($"[InplaceTranslation] no selection bounds {Log.Error(ex)}");
            return null;
        }
    }

    /// <summary>The caret of the foreground thread, if that thread shows one (classic edit controls do).</summary>
    internal static ScreenPoint? Caret() =>
        CaretGeometry.ThreadCaret() is { } caret ? new ScreenPoint((int)caret.Right, (int)caret.Y) : null;

    /// <summary>The right-top corner of the last rectangle. Destroys the array.</summary>
    private static unsafe ScreenPoint? LastRectangleEnd(SAFEARRAY* rects) =>
        CaretGeometry.LastRectangle(rects) is { } last ? new ScreenPoint((int)Math.Round(last.Right), (int)Math.Round(last.Y)) : null;
}
