using Windows.Win32;

namespace Diduny.Win.Native.Input;

/// <summary>The name Windows gives a physical key in the current keyboard layout (GetKeyNameText): "Esc", "T", "F5".</summary>
public static unsafe class KeyNames
{
    public static string Name(uint scanCode, bool extended, uint virtualKey)
    {
        // Letters and digits read as their virtual key, as Windows shows shortcuts (Ctrl+Alt+T).
        if (virtualKey is >= 0x30 and <= 0x39 or >= 0x41 and <= 0x5A)
        {
            return ((char)virtualKey).ToString();
        }

        var buffer = stackalloc char[64];
        var lParam = (int)((scanCode & 0xFF) << 16) | (extended ? 1 << 24 : 0);
        var length = PInvoke.GetKeyNameText(lParam, buffer, 64);
        return length > 0 ? new string(buffer, 0, length) : $"0x{scanCode:X2}";
    }
}
