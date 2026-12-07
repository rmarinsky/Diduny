using System.Runtime.InteropServices;
using Diduny.Win.Core.Logging;
using Diduny.Win.Core.PasteMark;
using Diduny.Win.Core.Typing.Papuga;
using Diduny.Win.Native.Selection;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.UI.Accessibility;
using Windows.Win32.UI.WindowsAndMessaging;

namespace Diduny.Win.Native.Input.Typing;

// Port of: AutoFixTargetValidator (startSession, isSecureField, the AX readback) and ManualReplacementSnapshot
// (focusedFieldIsSecure, focusedFieldIsPrivate) (Packages/PapugaKit/Sources/PapugaKit/Engine/). Spec 13 section 6.6.
/// <summary>
/// The focused text field through UI Automation, on the typing worker (MTA). Each UIA call has a 50 ms budget
/// (IUIAutomation2 connection and transaction timeouts); a timeout or a COM error reads as "nothing", never as an
/// exception. Never logs the text it reads.
/// </summary>
public sealed unsafe class FocusedField : IFocusedField
{
    /// <summary>Spec 13 section 6.6: the budget of one UIA call.</summary>
    public const uint BudgetMilliseconds = 50;

    private const int EsPassword = 0x0020;
    private const uint EmGetSel = 0x00B0;
    private const uint WmGetTextLength = 0x000E;
    private const uint WmGetText = 0x000D;

    private readonly Lazy<IUIAutomation> automation = new(Create);
    private readonly CaretGeometry caret = new();

    public FieldSnapshot? Snapshot()
    {
        var focusWindow = FocusWindow(out var foreground);
        if (foreground == default)
        {
            return null;
        }

        uint pid = 0;
        _ = PInvoke.GetWindowThreadProcessId(foreground, &pid);
        var image = ForegroundAppWatcher.ProcessFileName((nint)foreground.Value) ?? string.Empty;
        var win32Password = IsWin32PasswordEdit(focusWindow);
        try
        {
            if (Focused(foreground, focusWindow) is not { } element)
            {
                return new FieldSnapshot(new FieldSignature(pid, image, (nint)foreground.Value, 0, string.Empty), win32Password, false);
            }

            var signature = new FieldSignature(pid, image, (nint)foreground.Value, (int)element.CurrentControlType, Take(element.CurrentAutomationId));
            var password = win32Password || element.CurrentIsPassword;
            var readable = !password && (Pattern(element, UIA_PATTERN_ID.UIA_TextPatternId) is not null || Pattern(element, UIA_PATTERN_ID.UIA_ValuePatternId) is not null);
            return new FieldSnapshot(signature, password, readable);
        }
        catch (Exception ex) when (ex is COMException or InvalidCastException or NotImplementedException or TimeoutException)
        {
            Log.Input.Debug($"typing field snapshot failed {Log.Error(ex)}");
            return new FieldSnapshot(new FieldSignature(pid, image, (nint)foreground.Value, 0, string.Empty), win32Password, false);
        }
    }

    public bool IsPassword()
    {
        var focusWindow = FocusWindow(out var foreground);
        if (foreground == default)
        {
            return false;
        }

        if (IsWin32PasswordEdit(focusWindow))
        {
            return true;
        }

        try
        {
            return Focused(foreground, focusWindow)?.CurrentIsPassword == true;
        }
        catch (Exception ex) when (ex is COMException or InvalidCastException or NotImplementedException or TimeoutException)
        {
            return false;
        }
    }

    public string? TextBeforeCaret(int maxLength)
    {
        if (maxLength <= 0)
        {
            return string.Empty;
        }

        var focusWindow = FocusWindow(out var foreground);
        if (foreground == default || IsWin32PasswordEdit(focusWindow))
        {
            return null;
        }

        try
        {
            if (Focused(foreground, focusWindow) is not { } element || element.CurrentIsPassword)
            {
                return null;
            }

            if (Pattern(element, UIA_PATTERN_ID.UIA_TextPattern2Id) is IUIAutomationTextPattern2 pattern2
                && pattern2.GetCaretRange(out _) is { } caretRange
                && Before(caretRange, maxLength) is { } fromCaret)
            {
                return fromCaret;
            }

            if (Pattern(element, UIA_PATTERN_ID.UIA_TextPatternId) is IUIAutomationTextPattern pattern
                && pattern.GetSelection() is { Length: > 0 } ranges)
            {
                var selection = ranges.GetElement(ranges.Length - 1);
                // A non-empty selection: the caret is not after the typed word.
                return selection.CompareEndpoints(TextPatternRangeEndpoint.TextPatternRangeEndpoint_Start, selection, TextPatternRangeEndpoint.TextPatternRangeEndpoint_End) == 0
                    ? Before(selection, maxLength)
                    : null;
            }

            return Win32EditTextBeforeCaret(focusWindow, maxLength);
        }
        catch (Exception ex) when (ex is COMException or InvalidCastException or NotImplementedException or TimeoutException)
        {
            Log.Input.Debug($"typing readback failed {Log.Error(ex)}");
            return null;
        }
    }

    public CaretRect? Caret() => caret.Caret();

    private static IUIAutomation Create()
    {
        var created = (IUIAutomation)new CUIAutomation();
        if (created is IUIAutomation2 timed)
        {
            timed.ConnectionTimeout = BudgetMilliseconds;
            timed.TransactionTimeout = BudgetMilliseconds;
        }

        return created;
    }

    /// <summary>The UIA focus when it is in the foreground window's process; else the foreground thread's focus window.</summary>
    private IUIAutomationElement? Focused(HWND foreground, HWND focusWindow)
    {
        uint pid = 0;
        _ = PInvoke.GetWindowThreadProcessId(foreground, &pid);
        var focused = automation.Value.GetFocusedElement();
        if (focused is not null && (uint)focused.CurrentProcessId == pid)
        {
            return focused;
        }

        return automation.Value.ElementFromHandle(focusWindow.IsNull ? foreground : focusWindow);
    }

    private static object? Pattern(IUIAutomationElement element, UIA_PATTERN_ID id)
    {
        var pattern = element.GetCurrentPattern(id);
        return pattern;
    }

    /// <summary>Up to <paramref name="maxLength"/> characters before the start of a degenerate range.</summary>
    private static string? Before(IUIAutomationTextRange at, int maxLength)
    {
        var range = at.Clone();
        range.MoveEndpointByRange(TextPatternRangeEndpoint.TextPatternRangeEndpoint_End, at, TextPatternRangeEndpoint.TextPatternRangeEndpoint_Start);
        range.MoveEndpointByUnit(TextPatternRangeEndpoint.TextPatternRangeEndpoint_Start, TextUnit.TextUnit_Character, -maxLength);
        var text = Take(range.GetText(maxLength));
        return text.Length <= maxLength ? text : text[^maxLength..];
    }

    /// <summary>The string of a BSTR the callee allocated; frees it.</summary>
    private static string Take(BSTR value)
    {
        try
        {
            return value.ToString() ?? string.Empty;
        }
        finally
        {
            Marshal.FreeBSTR(value);
        }
    }

    /// <summary>A classic Win32 edit without a text pattern: its text counts only when the caret is at the end
    /// (EM_GETSEL; spec 13 section 6.6 Windows rule).</summary>
    private static string? Win32EditTextBeforeCaret(HWND window, int maxLength)
    {
        if (!IsEditClass(window))
        {
            return null;
        }

        if (!Send(window, WmGetTextLength, 0, 0, out var length) || length > 0xFFFF)
        {
            return null;
        }

        if (!Send(window, EmGetSel, 0, 0, out var selection))
        {
            return null;
        }

        var start = selection & 0xFFFF;
        var end = (selection >> 16) & 0xFFFF;
        if (start != end || end != length)
        {
            return null;
        }

        // WM_GETTEXT is marshalled across processes by the system for edit controls.
        var buffer = new char[length + 1];
        fixed (char* pointer = buffer)
        {
            if (!Send(window, WmGetText, (nuint)buffer.Length, (nint)pointer, out var copied))
            {
                return null;
            }

            var text = new string(pointer, 0, (int)Math.Min(copied, length));
            return text.Length <= maxLength ? text : text[^maxLength..];
        }
    }

    private static bool Send(HWND window, uint message, nuint wParam, nint lParam, out nuint result)
    {
        nuint value = 0;
        var ok = PInvoke.SendMessageTimeout(
            window, message, new WPARAM(wParam), new LPARAM(lParam),
            SEND_MESSAGE_TIMEOUT_FLAGS.SMTO_ABORTIFHUNG | SEND_MESSAGE_TIMEOUT_FLAGS.SMTO_BLOCK, BudgetMilliseconds, &value);
        result = value;
        return ok != 0;
    }

    /// <summary>GetGUIThreadInfo of the foreground thread: its focus window.</summary>
    private static HWND FocusWindow(out HWND foreground)
    {
        foreground = PInvoke.GetForegroundWindow();
        if (foreground.IsNull)
        {
            return default;
        }

        var info = new GUITHREADINFO { cbSize = (uint)sizeof(GUITHREADINFO) };
        return PInvoke.GetGUIThreadInfo(PInvoke.GetWindowThreadProcessId(foreground), ref info) ? info.hwndFocus : default;
    }

    /// <summary>ES_PASSWORD on a Win32 edit (Edit, RichEdit, WinForms edit classes). The style bit means something
    /// else on other classes, so the class is checked first.</summary>
    internal static bool IsWin32PasswordEdit(HWND window) =>
        !window.IsNull && IsEditClass(window)
        && (PInvoke.GetWindowLongPtr(window, WINDOW_LONG_PTR_INDEX.GWL_STYLE) & EsPassword) != 0;

    private static bool IsEditClass(HWND window)
    {
        if (window.IsNull)
        {
            return false;
        }

        var name = stackalloc char[64];
        var length = PInvoke.GetClassName(window, name, 64);
        return length > 0 && new ReadOnlySpan<char>(name, length).Contains("edit", StringComparison.OrdinalIgnoreCase);
    }
}
