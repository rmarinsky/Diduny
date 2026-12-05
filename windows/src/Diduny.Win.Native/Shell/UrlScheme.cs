using Microsoft.Win32;

namespace Diduny.Win.Native.Shell;

/// <summary>
/// Registers the <c>diduny://</c> scheme for the current user (HKCU\Software\Classes), as Info.plist
/// CFBundleURLTypes does on the Mac. Windows starts <c>"exe" "url"</c>; the single-instance pipe passes the link to
/// the running app.
/// </summary>
public static class UrlScheme
{
    public const string Name = "diduny";

    private static string KeyPath => $@"Software\Classes\{Name}";

    /// <summary>The exe the scheme opens now, or null.</summary>
    public static string? RegisteredExe()
    {
        using var command = Registry.CurrentUser.OpenSubKey(KeyPath + @"\shell\open\command");
        var value = command?.GetValue(null) as string;
        if (string.IsNullOrEmpty(value) || value[0] != '"')
        {
            return null;
        }

        var end = value.IndexOf('"', 1);
        return end > 1 ? value[1..end] : null;
    }

    /// <summary>
    /// Points the scheme at <paramref name="exePath"/>. Release builds always take the scheme. Dev and test builds
    /// take it only when no working registration exists, so a dev run never steals links from an installed Diduny.
    /// The exe path changes with each Velopack update, so the app calls this on every launch.
    /// </summary>
    public static bool Register(string exePath, bool takeOver)
    {
        var current = RegisteredExe();
        if (string.Equals(current, exePath, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        if (!takeOver && current is not null && File.Exists(current))
        {
            return false;
        }

        using var key = Registry.CurrentUser.CreateSubKey(KeyPath);
        key.SetValue(null, "URL:Diduny");
        key.SetValue("URL Protocol", string.Empty);
        using (var icon = key.CreateSubKey("DefaultIcon"))
        {
            icon.SetValue(null, $"\"{exePath}\",0");
        }

        using var command = key.CreateSubKey(@"shell\open\command");
        command.SetValue(null, $"\"{exePath}\" \"%1\"");
        return true;
    }
}
