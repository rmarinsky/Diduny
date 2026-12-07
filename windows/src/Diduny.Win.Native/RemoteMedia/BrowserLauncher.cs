using System.Diagnostics;
using Diduny.Win.Core.Batches;
using Diduny.Win.Core.Logging;
using Diduny.Win.Core.RemoteMedia;
using Microsoft.Win32;

namespace Diduny.Win.Native.RemoteMedia;

public enum BrowserOpenError { BrowserUnavailable, CloseFirefoxFirst }

// Port of: BrowserOpenError (Diduny/Core/Services/RemoteMediaService.swift)
public sealed class BrowserOpenException(BrowserOpenError error) : Exception(error.ToString())
{
    public BrowserOpenError Error { get; } = error;

    public string MessageKey => Error == BrowserOpenError.CloseFirefoxFirst ? RemoteMessageKeys.CloseFirefoxFirst : RemoteMessageKeys.BrowserUnavailable;
}

/// <summary>A browser start: the exe (null = the system default handler of the URL) and its arguments.</summary>
public sealed record BrowserLaunch(string? Executable, IReadOnlyList<string> Arguments, string Url);

// Port of: BrowserSessionStore.discover() and BrowserSession.openYouTube (Diduny/Core/Services/RemoteMediaService.swift)
/// <summary>
/// Windows browser detection and launch (spec 14 section 7.4): a browser is installed when its exe is registered under
/// <c>App Paths</c> (HKCU or HKLM) and exists; profiles come from <see cref="BrowserSessions"/>. Open YouTube starts the
/// exe with the Mac arguments through an argument list (no shell); "No browser" opens the URL in the default browser.
/// Never logs profile names, paths or URLs.
/// </summary>
public static class BrowserLauncher
{
    private const string AppPaths = @"SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths\";

    public static string ExecutableName(BrowserKind browser) => browser switch
    {
        BrowserKind.Brave => "brave.exe",
        BrowserKind.Chrome => "chrome.exe",
        BrowserKind.Edge => "msedge.exe",
        BrowserKind.Firefox => "firefox.exe",
        _ => "zen.exe", // [unverified] spec 14 section 7.4
    };

    /// <summary>The exe of an installed browser from App Paths, or null.</summary>
    public static string? ExecutablePath(BrowserKind browser)
    {
        foreach (var hive in new[] { RegistryHive.CurrentUser, RegistryHive.LocalMachine })
        {
            foreach (var view in new[] { RegistryView.Registry64, RegistryView.Registry32 })
            {
                try
                {
                    using var baseKey = RegistryKey.OpenBaseKey(hive, view);
                    using var key = baseKey.OpenSubKey(AppPaths + ExecutableName(browser));
                    if (key?.GetValue(null) is string value && value.Trim('"') is { Length: > 0 } path && File.Exists(path))
                    {
                        return path;
                    }
                }
                catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or IOException)
                {
                    // Not readable: treat as not installed.
                }
            }
        }

        return null;
    }

    public static IReadOnlySet<BrowserKind> InstalledBrowsers(Func<BrowserKind, string?>? executablePath = null)
    {
        executablePath ??= ExecutablePath;
        return Enum.GetValues<BrowserKind>().Where(b => executablePath(b) is not null).ToHashSet();
    }

    /// <summary>The sessions of the browsers on this PC (the recovery box and the composer picker).</summary>
    public static IReadOnlyList<BrowserSession> Discover()
    {
        var sessions = BrowserSessions.Discover(
            InstalledBrowsers(),
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData));
        Log.App.Info($"browser sessions found count={sessions.Count}");
        return sessions;
    }

    /// <summary>What Open YouTube starts. Throws <see cref="BrowserOpenException"/> as the Mac does.</summary>
    public static BrowserLaunch Resolve(BrowserSession? session, Uri url, Func<BrowserKind, string?> executablePath, Func<BrowserKind, bool> isRunning)
    {
        if (session is null)
        {
            return new BrowserLaunch(null, [], url.AbsoluteUri);
        }

        var executable = executablePath(session.Browser) ?? throw new BrowserOpenException(BrowserOpenError.BrowserUnavailable);

        // Firefox's remote process can ignore a requested profile: it must be closed first.
        if (BrowserSessions.IsFirefoxFamily(session.Browser) && session.ProfileId is not null && isRunning(session.Browser))
        {
            throw new BrowserOpenException(BrowserOpenError.CloseFirefoxFirst);
        }

        return new BrowserLaunch(executable, BrowserSessions.LaunchArguments(session, url), url.AbsoluteUri);
    }

    public static void OpenYouTube(BrowserSession? session, Uri url)
    {
        var launch = Resolve(session, url, ExecutablePath, IsRunning);
        ProcessStartInfo start;
        if (launch.Executable is null)
        {
            start = new ProcessStartInfo(launch.Url) { UseShellExecute = true };
        }
        else
        {
            start = new ProcessStartInfo(launch.Executable) { UseShellExecute = false };
            foreach (var argument in launch.Arguments)
            {
                start.ArgumentList.Add(argument);
            }
        }

        try
        {
            using var process = Process.Start(start);
        }
        catch (System.ComponentModel.Win32Exception ex)
        {
            Log.App.Warning($"browser did not start {Log.Error(ex)}");
            throw new BrowserOpenException(BrowserOpenError.BrowserUnavailable);
        }
    }

    private static bool IsRunning(BrowserKind browser)
    {
        var processes = Process.GetProcessesByName(Path.GetFileNameWithoutExtension(ExecutableName(browser)));
        foreach (var process in processes)
        {
            process.Dispose();
        }

        return processes.Length > 0;
    }
}
