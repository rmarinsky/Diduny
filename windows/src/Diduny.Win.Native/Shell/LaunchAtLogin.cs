using Microsoft.Win32;

namespace Diduny.Win.Native.Shell;

/// <summary>
/// Spec 08 section 9 (<c>launchAtLogin</c>): the <c>HKCU\Software\Microsoft\Windows\CurrentVersion\Run</c> value.
/// The app starts with <c>--background</c> so the main window stays hidden at sign-in.
/// </summary>
public sealed class LaunchAtLogin(string valueName)
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";

    public bool IsEnabled
    {
        get
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKey);
            return key?.GetValue(valueName) is string;
        }
    }

    public void Set(bool enabled, string exePath)
    {
        using var key = Registry.CurrentUser.CreateSubKey(RunKey, writable: true);
        if (enabled)
        {
            key.SetValue(valueName, $"\"{exePath}\" --background", RegistryValueKind.String);
        }
        else
        {
            key.DeleteValue(valueName, throwOnMissingValue: false);
        }
    }
}
