# Asks the window in front to switch to a keyboard layout (KLID, for example 00020422 = Ukrainian Enhanced).
param([string]$Klid)
Add-Type @"
using System; using System.Runtime.InteropServices;
public static class L {
  [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();
  [DllImport("user32.dll")] public static extern IntPtr LoadKeyboardLayout(string id, uint flags);
  [DllImport("user32.dll")] public static extern bool PostMessage(IntPtr h, uint m, IntPtr w, IntPtr l);
  [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr h, IntPtr p);
  [DllImport("user32.dll")] public static extern IntPtr GetKeyboardLayout(uint t);
}
"@
$hkl = [L]::LoadKeyboardLayout($Klid, 0)
$fg = [L]::GetForegroundWindow()
[L]::PostMessage($fg, 0x50, [IntPtr]0, $hkl) | Out-Null
Start-Sleep -Milliseconds 300
"layout=0x{0:X}" -f [L]::GetKeyboardLayout([L]::GetWindowThreadProcessId($fg, [IntPtr]::Zero)).ToInt64()
