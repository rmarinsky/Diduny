# Prints the keyboard layout of the window in front.
Add-Type @"
using System; using System.Runtime.InteropServices;
public static class G {
  [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();
  [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr h, IntPtr p);
  [DllImport("user32.dll")] public static extern IntPtr GetKeyboardLayout(uint t);
}
"@
"layout=0x{0:X}" -f [G]::GetKeyboardLayout([G]::GetWindowThreadProcessId([G]::GetForegroundWindow(), [IntPtr]::Zero)).ToInt64()
