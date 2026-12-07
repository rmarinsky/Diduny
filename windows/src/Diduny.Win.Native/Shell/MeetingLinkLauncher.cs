using System.Diagnostics;
using Diduny.Win.Core.Calendar;
using Diduny.Win.Core.Logging;
using Microsoft.Win32;
using Windows.Win32;
using Windows.Win32.UI.Shell;

namespace Diduny.Win.Native.Shell;

/// <summary>A browser from <c>SOFTWARE\Clients\StartMenuInternet</c>: the key name and its display name.</summary>
public sealed record BrowserChoice(string Key, string Name);

// Port of: AppDelegate.openMeetingLink (Diduny/App/AppDelegate+Calendar.swift), with the Windows rules of spec 12
// section 4.4 [new for Windows]: the Zoom or Teams app when asked and its scheme has a handler, else the chosen browser
// from StartMenuInternet, else the default browser (ShellExecuteEx). Never logs the link.
public static class MeetingLinkLauncher
{
    private const string BrowsersKey = @"SOFTWARE\Clients\StartMenuInternet";

    /// <summary>Opens a validated meeting link. False when nothing could open it.</summary>
    public static bool Open(string url, bool openInApps, string? browserKey)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out _))
        {
            return false;
        }

        var configuration = new CalendarConfiguration { OpenInApps = openInApps, BrowserBundleId = browserKey };
        var target = CalendarMeetingRules.OpenTarget(url, configuration, app => Uri.TryCreate(app, UriKind.Absolute, out var a) && HasHandler(a.Scheme));
        switch (target)
        {
            case { IsApp: true }:
                Log.App.Info($"meeting link opens in app scheme={Log.Public(new Uri(target.Url).Scheme)}");
                return ShellOpen(target.Url) || ShellOpen(url);
            case { Browser: { } key }:
                if (OpenInBrowser(key, url))
                {
                    Log.App.Info($"meeting link opens in the chosen browser");
                    return true;
                }

                Log.App.Warning($"chosen browser failed, default browser opens the link");
                return ShellOpen(url);
            default:
                return ShellOpen(url);
        }
    }

    /// <summary>The installed browsers, "Default browser" not included, sorted by name (HKCU wins over HKLM).</summary>
    public static IReadOnlyList<BrowserChoice> InstalledBrowsers()
    {
        var found = new Dictionary<string, BrowserChoice>(StringComparer.OrdinalIgnoreCase);
        foreach (var hive in new[] { Registry.CurrentUser, Registry.LocalMachine })
        {
            try
            {
                using var root = hive.OpenSubKey(BrowsersKey);
                if (root is null)
                {
                    continue;
                }

                foreach (var name in root.GetSubKeyNames())
                {
                    using var key = root.OpenSubKey(name);
                    var display = key?.GetValue(null) as string;
                    if (!found.ContainsKey(name) && key?.OpenSubKey(@"shell\open\command") is { } command)
                    {
                        command.Dispose();
                        found[name] = new BrowserChoice(name, string.IsNullOrWhiteSpace(display) ? name : display);
                    }
                }
            }
            catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or IOException)
            {
                Log.App.Warning($"browser list read failed {Log.Error(ex)}");
            }
        }

        return [.. found.Values.OrderBy(b => b.Name, StringComparer.CurrentCultureIgnoreCase)];
    }

    /// <summary>A scheme (<c>zoommtg</c>, <c>msteams</c>) has an open command (AssocQueryString ASSOCSTR_COMMAND).</summary>
    public static unsafe bool HasHandler(string scheme)
    {
        uint length = 0;
        var result = PInvoke.AssocQueryString(ASSOCF.ASSOCF_NONE, ASSOCSTR.ASSOCSTR_COMMAND, scheme, "open", null, ref length);
        return (result.Succeeded || result.Value == 1) && length > 1;
    }

    /// <summary>The executable of a <c>shell\open\command</c> value: the quoted path, or the text before the first space.</summary>
    internal static string? CommandExecutable(string? command)
    {
        if (string.IsNullOrWhiteSpace(command))
        {
            return null;
        }

        var text = command.Trim();
        if (text.StartsWith('"'))
        {
            var end = text.IndexOf('"', 1);
            return end > 1 ? text[1..end] : null;
        }

        var space = text.IndexOf(' ', StringComparison.Ordinal);
        return space < 0 ? text : text[..space];
    }

    private static bool OpenInBrowser(string key, string url)
    {
        foreach (var hive in new[] { Registry.CurrentUser, Registry.LocalMachine })
        {
            try
            {
                using var command = hive.OpenSubKey($@"{BrowsersKey}\{key}\shell\open\command");
                if (CommandExecutable(command?.GetValue(null) as string) is not { } exe || !File.Exists(exe))
                {
                    continue;
                }

                var start = new ProcessStartInfo(exe) { UseShellExecute = false };
                start.ArgumentList.Add(url);
                using var process = Process.Start(start);
                return process is not null;
            }
            catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or System.Security.SecurityException or UnauthorizedAccessException or IOException or InvalidOperationException)
            {
                Log.App.Warning($"browser start failed {Log.Error(ex)}");
                return false;
            }
        }

        return false;
    }

    private static bool ShellOpen(string target)
    {
        try
        {
            using var process = Process.Start(new ProcessStartInfo(target) { UseShellExecute = true });
            return true;
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            Log.App.Warning($"meeting link open failed {Log.Error(ex)}");
            return false;
        }
    }
}
