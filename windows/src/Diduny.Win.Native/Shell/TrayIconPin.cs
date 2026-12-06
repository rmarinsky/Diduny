using Microsoft.Win32;

namespace Diduny.Win.Native.Shell;

/// <summary>
/// Spec 05 section 4.2 (tray pin check): Windows 11 keeps one key per tray icon under
/// <c>HKCU\Control Panel\NotifyIconSettings\&lt;id&gt;</c> with <c>ExecutablePath</c> and <c>IsPromoted</c> (1 = shown
/// on the taskbar). Read only, never written; the result only shows a check mark. The settings page is
/// <c>ms-settings:taskbar</c>.
/// </summary>
public static class TrayIconPin
{
    public const string SettingsUri = "ms-settings:taskbar";

    private const string SettingsKey = @"Control Panel\NotifyIconSettings";

    /// <summary>True = shown on the taskbar, false = hidden in the overflow, null = no entry (Windows 10, or not yet seen).</summary>
    public static bool? IsPromoted(string exePath)
    {
        try
        {
            using var root = Registry.CurrentUser.OpenSubKey(SettingsKey);
            if (root is null)
            {
                return null;
            }

            var entries = new List<(string? Path, int? Promoted)>();
            foreach (var name in root.GetSubKeyNames())
            {
                using var key = root.OpenSubKey(name);
                entries.Add((key?.GetValue("ExecutablePath") as string, key?.GetValue("IsPromoted") as int?));
            }

            return Evaluate(entries, exePath);
        }
        catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or IOException)
        {
            return null;
        }
    }

    /// <summary>
    /// The entry whose <c>ExecutablePath</c> is <paramref name="exePath"/>. Windows writes some paths with a known-folder
    /// GUID first (<c>{6D809377-...}\Diduny\Diduny.exe</c>); then the rest must end <paramref name="exePath"/>.
    /// A missing <c>IsPromoted</c> value means not promoted.
    /// </summary>
    public static bool? Evaluate(IEnumerable<(string? Path, int? Promoted)> entries, string exePath)
    {
        ArgumentNullException.ThrowIfNull(entries);
        foreach (var (path, promoted) in entries)
        {
            if (path is not null && Matches(path, exePath))
            {
                return promoted == 1;
            }
        }

        return null;
    }

    private static bool Matches(string stored, string exePath)
    {
        if (string.Equals(stored, exePath, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        var close = stored.StartsWith('{') ? stored.IndexOf('}', StringComparison.Ordinal) : -1;
        return close > 0 && close + 1 < stored.Length && exePath.EndsWith(stored[(close + 1)..], StringComparison.OrdinalIgnoreCase);
    }
}
