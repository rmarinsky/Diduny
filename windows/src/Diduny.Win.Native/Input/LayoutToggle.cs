using Microsoft.Win32;

namespace Diduny.Win.Native.Input;

/// <summary>
/// Does Windows switch keyboard layouts on Ctrl+Shift? HKCU\Keyboard Layout\Toggle: "Hotkey" / "Language Hotkey"
/// switch languages, "Layout Hotkey" switches layouts of one language; value "2" = Ctrl+Shift.
/// A missing value means the Windows default (DECISIONS v4): Language Hotkey 1 (Alt+Shift), Layout Hotkey 2 (Ctrl+Shift).
/// </summary>
public static class LayoutToggle
{
    public static bool IsCtrlShift()
    {
        using var key = Registry.CurrentUser.OpenSubKey(@"Keyboard Layout\Toggle");
        return IsCtrlShift(
            key?.GetValue("Hotkey") as string,
            key?.GetValue("Language Hotkey") as string,
            key?.GetValue("Layout Hotkey") as string);
    }

    public static bool IsCtrlShift(string? hotkey, string? languageHotkey, string? layoutHotkey)
    {
        var language = languageHotkey ?? hotkey ?? "1";
        var layout = layoutHotkey ?? "2";
        return language == "2" || layout == "2";
    }
}
