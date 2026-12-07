using System.Text.RegularExpressions;

namespace Diduny.Win.Core.Meetings.Detection;

// Port of: MeetingClient.rawValue / displayName (Diduny/Core/Services/MeetingJoinMonitor.swift)
/// <summary>Client ids for logs and display names. Display names are proper nouns and are not localized (spec 11
/// section 7.1). The Mac names Slack "Slack Huddle"; spec 11 section 7.1 lists "Slack", which Windows follows.</summary>
public static class CallClients
{
    /// <summary>The Mac case order: the last tie-break between several valid calls.</summary>
    public static readonly IReadOnlyList<CallClient> All =
        [CallClient.Zoom, CallClient.Teams, CallClient.GoogleMeet, CallClient.Webex, CallClient.SlackHuddle, CallClient.FaceTime];

    /// <summary>The Mac raw value; the only client data a log may hold.</summary>
    public static string RawValue(this CallClient client) => client switch
    {
        CallClient.Zoom => "zoom",
        CallClient.Teams => "teams",
        CallClient.GoogleMeet => "googleMeet",
        CallClient.Webex => "webex",
        CallClient.SlackHuddle => "slackHuddle",
        _ => "faceTime",
    };

    public static string DisplayName(this CallClient client) => client switch
    {
        CallClient.Zoom => "Zoom",
        CallClient.Teams => "Microsoft Teams",
        CallClient.GoogleMeet => "Google Meet",
        CallClient.Webex => "Webex",
        CallClient.SlackHuddle => "Slack",
        _ => "FaceTime",
    };
}

// Port of: MeetingSignal (Diduny/Core/Services/MeetingJoinMonitor.swift). IsBrowser = Source.browser.
/// <summary>One call client as one scan saw it (spec 11 section 7.1).</summary>
public sealed record AppSignal(
    CallClient Client,
    bool IsBrowser,
    bool InputActive,
    bool OutputActive,
    bool HasCallWindow,
    bool CallWindowIsForeground)
{
    /// <summary>Native: (input and output) or (call window and (input or output)). Browser: call window and (input or
    /// output).</summary>
    public bool IsValid => IsBrowser
        ? HasCallWindow && (InputActive || OutputActive)
        : (InputActive && OutputActive) || (HasCallWindow && (InputActive || OutputActive));
}

// Port of: MeetingAudioProcessSnapshot. Windows names a process by its image file name, not a bundle id.
/// <summary>A process with an active audio session. <paramref name="ImageName"/>: the exe file name; never logged.</summary>
public sealed record CallAudioProcess(string ImageName, bool InputActive, bool OutputActive);

// Port of: MeetingWindowSnapshot. IsForeground = isFrontmost: the call window highest in the z-order.
/// <summary>A visible top-level window of a supported app. The title stays in memory; never logged.</summary>
public sealed record CallWindow(string ImageName, string Title, bool IsForeground);

/// <summary>What one scan read: audio sessions and windows of the supported apps. Without per-process audio
/// (<paramref name="SupportsProcessActivity"/> false) only <paramref name="SystemInputActive"/> is known.</summary>
public sealed record CallSnapshot(
    IReadOnlyList<CallAudioProcess> Audio,
    IReadOnlyList<CallWindow> Windows,
    bool SupportsProcessActivity = true,
    bool SystemInputActive = false)
{
    public static readonly CallSnapshot Empty = new([], []);
}

// Port of: MeetingJoinMonitor.nativeMeetingClient / BrowserKind (Diduny/Core/Services/MeetingJoinMonitor.swift,
// RemoteMediaService.swift:429-462) with Windows process image names (spec 11 section 7.2).
// OPEN-QUESTION Q35: the Webex names and the browser list are to be confirmed on current builds; no Opera or Arc.
/// <summary>Which process image is which call client or browser. Case-insensitive file names.</summary>
public static class CallApps
{
    /// <summary>Brave, Chrome, Edge, Firefox, Zen (the Mac list without Safari).</summary>
    public static readonly IReadOnlyList<string> Browsers = ["brave.exe", "chrome.exe", "msedge.exe", "firefox.exe", "zen.exe"];

    /// <summary>The new Teams plays audio through WebView2 child processes; their parent chain is walked.</summary>
    public const string WebView2 = "msedgewebview2.exe";

    private static readonly Dictionary<string, CallClient> NativeImages = new(StringComparer.OrdinalIgnoreCase)
    {
        ["zoom.exe"] = CallClient.Zoom,
        ["ms-teams.exe"] = CallClient.Teams,
        ["teams.exe"] = CallClient.Teams,
        ["ciscocollabhost.exe"] = CallClient.Webex,
        ["webexmta.exe"] = CallClient.Webex,
        ["atmgr.exe"] = CallClient.Webex,
        ["slack.exe"] = CallClient.SlackHuddle,
    };

    public static CallClient? NativeClient(string imageName) =>
        NativeImages.TryGetValue(imageName, out var client) ? client : null;

    public static bool IsBrowser(string imageName) => Browsers.Contains(imageName, StringComparer.OrdinalIgnoreCase);

    // Port of: isSupportedApplicationBundle
    public static bool IsSupported(string imageName) => NativeClient(imageName) is not null || IsBrowser(imageName);
}

// Port of: MeetingJoinMonitor.browserMeetingClient / isNativeCallWindow / isCallWindow / frontmostCallWindowID /
// signals(audio:windows:) (Diduny/Core/Services/MeetingJoinMonitor.swift)
/// <summary>The pure part of the call detector: titles and audio activity to signals.</summary>
public static partial class CallSignals
{
    /// <summary>A browser tab title to its call client (lowercased match).</summary>
    public static CallClient? BrowserMeetingClient(string title)
    {
        ArgumentNullException.ThrowIfNull(title);
        var lower = title.ToLowerInvariant();
        if (lower.Contains("google meet", StringComparison.Ordinal) || MeetCode().IsMatch(lower))
        {
            return CallClient.GoogleMeet;
        }

        if (lower.Contains("zoom", StringComparison.Ordinal) && (lower.Contains("meeting", StringComparison.Ordinal) || lower.Contains("webinar", StringComparison.Ordinal)))
        {
            return CallClient.Zoom;
        }

        if (lower.Contains("microsoft teams", StringComparison.Ordinal) && (lower.Contains("meeting", StringComparison.Ordinal) || lower.Contains("call", StringComparison.Ordinal)))
        {
            return CallClient.Teams;
        }

        if (lower.Contains("webex", StringComparison.Ordinal) && (lower.Contains("meeting", StringComparison.Ordinal) || lower.Contains("personal room", StringComparison.Ordinal)))
        {
            return CallClient.Webex;
        }

        return null;
    }

    /// <summary>A native client's window title says a call runs in it.</summary>
    public static bool IsNativeCallWindow(string title, CallClient client)
    {
        ArgumentNullException.ThrowIfNull(title);
        var lower = title.ToLowerInvariant();
        bool Any(params string[] words) => words.Any(word => lower.Contains(word, StringComparison.Ordinal));
        return client switch
        {
            CallClient.Zoom => Any("meeting", "webinar", "waiting room", "joining"),
            CallClient.Teams => Any("meeting", "call", "lobby"),
            CallClient.Webex => Any("meeting", "webinar", "personal room"),
            CallClient.SlackHuddle => Any("huddle"),
            CallClient.FaceTime => Any("facetime", "call"),
            _ => false,
        };
    }

    /// <summary>A supported app's window that holds a call (native title rule, or a browser tab of a call).</summary>
    public static bool IsCallWindow(string imageName, string title)
    {
        if (CallApps.NativeClient(imageName) is { } client)
        {
            return IsNativeCallWindow(title, client);
        }

        return CallApps.IsBrowser(imageName) && BrowserMeetingClient(title) is not null;
    }

    /// <summary>The call window highest in the z-order (<paramref name="orderedWindowIds"/> top first).</summary>
    public static T? FrontmostCallWindowId<T>(IEnumerable<T> callWindowIds, IEnumerable<T> orderedWindowIds)
        where T : struct
    {
        var calls = callWindowIds.ToHashSet();
        foreach (var id in orderedWindowIds)
        {
            if (calls.Contains(id))
            {
                return id;
            }
        }

        return null;
    }

    /// <summary>Signals of every client that is valid now: native first, then at most one browser tab per client
    /// (the foreground call window first).</summary>
    public static IReadOnlyList<AppSignal> From(CallSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        var audio = snapshot.Audio;
        var windows = snapshot.Windows;
        var perProcess = snapshot.SupportsProcessActivity;
        var result = new List<AppSignal>();
        foreach (var client in CallClients.All)
        {
            var nativeAudio = audio.Where(a => CallApps.NativeClient(a.ImageName) == client).ToList();
            var nativeWindows = windows.Where(w => CallApps.NativeClient(w.ImageName) == client && IsNativeCallWindow(w.Title, client)).ToList();
            var native = new AppSignal(
                client,
                IsBrowser: false,
                InputActive: perProcess ? nativeAudio.Any(a => a.InputActive) : snapshot.SystemInputActive,
                OutputActive: perProcess && nativeAudio.Any(a => a.OutputActive),
                HasCallWindow: nativeWindows.Count > 0,
                CallWindowIsForeground: nativeWindows.Any(w => w.IsForeground));
            if (native.IsValid)
            {
                result.Add(native);
            }

            var tabs = windows
                .Where(w => CallApps.IsBrowser(w.ImageName) && BrowserMeetingClient(w.Title) == client)
                .OrderBy(w => w.IsForeground ? 0 : 1);
            foreach (var window in tabs)
            {
                var browserAudio = audio.Where(a => string.Equals(a.ImageName, window.ImageName, StringComparison.OrdinalIgnoreCase)).ToList();
                var signal = new AppSignal(
                    client,
                    IsBrowser: true,
                    InputActive: perProcess ? browserAudio.Any(a => a.InputActive) : snapshot.SystemInputActive,
                    OutputActive: perProcess && browserAudio.Any(a => a.OutputActive),
                    HasCallWindow: true,
                    CallWindowIsForeground: window.IsForeground);
                if (signal.IsValid)
                {
                    result.Add(signal);
                    break;
                }
            }
        }

        return result;
    }

    /// <summary>Port of the <c>captureSignals</c> guard: with no supported app making sound (or no input anywhere,
    /// without per-process audio) the windows are not read at all.</summary>
    public static bool HasAudioCandidate(IReadOnlyList<CallAudioProcess> audio, bool supportsProcessActivity, bool systemInputActive)
    {
        ArgumentNullException.ThrowIfNull(audio);
        return supportsProcessActivity
            ? audio.Any(a => (a.InputActive || a.OutputActive) && CallApps.IsSupported(a.ImageName))
            : systemInputActive;
    }

    [GeneratedRegex(@"\bmeet\b.*\b[a-z]{3}-[a-z]{4}-[a-z]{3}\b", RegexOptions.CultureInvariant)]
    private static partial Regex MeetCode();
}
