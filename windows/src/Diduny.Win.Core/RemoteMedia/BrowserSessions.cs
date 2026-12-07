using System.Text.Json;
using Diduny.Win.Core.Batches;

namespace Diduny.Win.Core.RemoteMedia;

// Port of: BrowserKind (rawValue, cookieSource), BrowserSession (selectionID, cookieArgument, launchArguments) and
// BrowserSessionStore (discoverChromium, discoverFirefox, discover, selected) (Diduny/Core/Services/RemoteMediaService.swift)
/// <summary>
/// Browser sessions for YouTube cookies (spec 14 section 7.4). Windows: no Safari; profile lists under
/// <c>%LOCALAPPDATA%</c> (Chromium <c>Local State</c>) and <c>%APPDATA%</c> (Firefox, Zen <c>profiles.ini</c>); the
/// "No browser" choice (Q96) is a null session with the selection id <c>none|</c>. Profile names and paths are never logged.
/// </summary>
public static class BrowserSessions
{
    /// <summary>Selection id of "No browser (public videos only)" (spec 14 section 15.1, Q96).</summary>
    public const string NoBrowserSelectionId = "none|";

    /// <summary>The Mac raw value: brave, chrome, edge, firefox, zen.</summary>
    public static string RawValue(BrowserKind browser) => browser.ToString().ToLowerInvariant();

    public static BrowserKind? ParseRawValue(string value) =>
        Enum.GetValues<BrowserKind>().Cast<BrowserKind?>().FirstOrDefault(b => RawValue(b!.Value) == value);

    /// <summary>yt-dlp has no Zen source; Zen profiles are Firefox profiles.</summary>
    public static string CookieSource(BrowserKind browser) => browser == BrowserKind.Zen ? "firefox" : RawValue(browser);

    public static bool IsFirefoxFamily(BrowserKind browser) => browser is BrowserKind.Firefox or BrowserKind.Zen;

    public static string SelectionId(BrowserSession? session) =>
        session is null ? NoBrowserSelectionId : RawValue(session.Browser) + "|" + (session.ProfileId ?? string.Empty);

    /// <summary>The Mac <c>id</c>: the profile id, else the browser raw value.</summary>
    public static string Id(BrowserSession session) => session.ProfileId ?? RawValue(session.Browser);

    public static string CookieArgument(BrowserSession session) =>
        session.ProfileId is { } profile ? CookieSource(session.Browser) + ":" + profile : CookieSource(session.Browser);

    /// <summary>Display name: "&lt;Browser&gt; — &lt;profile&gt;" or the browser name; <paramref name="browserName"/> gives the localized browser name.</summary>
    public static string DisplayName(BrowserSession session, Func<BrowserKind, string> browserName) =>
        session.ProfileName is { } profile ? browserName(session.Browser) + " — " + profile : browserName(session.Browser);

    /// <summary>The English browser names of the Mac (they are the same in Ukrainian).</summary>
    public static string EnglishBrowserName(BrowserKind browser) => browser switch
    {
        BrowserKind.Brave => "Brave",
        BrowserKind.Chrome => "Google Chrome",
        BrowserKind.Edge => "Microsoft Edge",
        BrowserKind.Firefox => "Firefox",
        _ => "Zen",
    };

    public static IReadOnlyList<string> LaunchArguments(BrowserSession session, Uri url)
    {
        var address = url.AbsoluteUri;
        if (IsFirefoxFamily(session.Browser))
        {
            return session.ProfileId is { } profile ? ["--no-remote", "--profile", profile, "--new-tab", address] : ["--new-tab", address];
        }

        return session.ProfileId is { } id ? ["--profile-directory=" + id, "--new-window", address] : ["--new-window", address];
    }

    /// <summary>Profiles of <c>Local State</c> → <c>profile.info_cache</c> whose folder exists; <c>Default</c> first, then natural order.</summary>
    public static IReadOnlyList<BrowserSession> DiscoverChromium(BrowserKind browser, string userDataDirectory)
    {
        Dictionary<string, string> profiles = [];
        try
        {
            using var document = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(userDataDirectory, "Local State")));
            if (document.RootElement.ValueKind != JsonValueKind.Object
                || !document.RootElement.TryGetProperty("profile", out var profile) || profile.ValueKind != JsonValueKind.Object
                || !profile.TryGetProperty("info_cache", out var cache) || cache.ValueKind != JsonValueKind.Object)
            {
                return [];
            }

            foreach (var entry in cache.EnumerateObject())
            {
                if (entry.Value.ValueKind != JsonValueKind.Object)
                {
                    return []; // Swift: the cast to [String: [String: Any]] fails as a whole
                }

                profiles[entry.Name] = entry.Value.TryGetProperty("name", out var name) && name.ValueKind == JsonValueKind.String
                    ? name.GetString()!
                    : entry.Name;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return [];
        }

        return profiles
            .Where(p => Directory.Exists(Path.Combine(userDataDirectory, p.Key)))
            .Select(p => new BrowserSession(browser, p.Key, p.Value))
            .OrderBy(s => s.ProfileId == "Default" ? 0 : 1)
            .ThenBy(s => s.ProfileId, NaturalComparer.Instance)
            .ToList();
    }

    /// <summary>Profiles of <c>profiles.ini</c> (<c>[Profile*]</c> sections, <c>Path</c>, <c>IsRelative</c>, <c>Name</c>) whose folder exists.</summary>
    public static IReadOnlyList<BrowserSession> DiscoverFirefox(BrowserKind browser, string userDataDirectory)
    {
        string text;
        try
        {
            text = File.ReadAllText(Path.Combine(userDataDirectory, "profiles.ini"));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return [];
        }

        var sections = new Dictionary<string, Dictionary<string, string>>(StringComparer.Ordinal);
        string? current = null;
        foreach (var rawLine in text.Split(["\r\n", "\n", "\r"], StringSplitOptions.None))
        {
            var line = rawLine.Trim();
            if (line.StartsWith('[') && line.EndsWith(']'))
            {
                var section = line[1..^1];
                current = section.StartsWith("Profile", StringComparison.Ordinal) ? section : null;
            }
            else if (current is not null && line.IndexOf('=', StringComparison.Ordinal) is var separator and >= 0)
            {
                if (!sections.TryGetValue(current, out var values))
                {
                    sections[current] = values = new Dictionary<string, string>(StringComparer.Ordinal);
                }

                values[line[..separator]] = line[(separator + 1)..];
            }
        }

        var result = new List<BrowserSession>();
        foreach (var section in sections.Keys.Order(StringComparer.Ordinal))
        {
            var values = sections[section];
            if (!values.TryGetValue("Path", out var path))
            {
                continue;
            }

            var profilePath = values.GetValueOrDefault("IsRelative") == "1"
                ? Path.GetFullPath(Path.Combine(userDataDirectory, path.Replace('/', Path.DirectorySeparatorChar)))
                : Path.GetFullPath(path);
            if (!Directory.Exists(profilePath))
            {
                continue;
            }

            result.Add(new BrowserSession(browser, profilePath, values.GetValueOrDefault("Name") ?? Path.GetFileName(profilePath.TrimEnd(Path.DirectorySeparatorChar))));
        }

        return result;
    }

    /// <summary>Windows profile folders (spec 14 section 7.4).</summary>
    public static string ProfileDirectory(BrowserKind browser, string localAppData, string roamingAppData) => browser switch
    {
        BrowserKind.Brave => Path.Combine(localAppData, "BraveSoftware", "Brave-Browser", "User Data"),
        BrowserKind.Chrome => Path.Combine(localAppData, "Google", "Chrome", "User Data"),
        BrowserKind.Edge => Path.Combine(localAppData, "Microsoft", "Edge", "User Data"),
        BrowserKind.Firefox => Path.Combine(roamingAppData, "Mozilla", "Firefox"),
        _ => Path.Combine(roamingAppData, "zen"),
    };

    /// <summary>Sessions of the installed browsers in the Mac order. A Chromium browser or Firefox with no profiles gives one session without a profile; Zen with none gives nothing.</summary>
    public static IReadOnlyList<BrowserSession> Discover(IReadOnlySet<BrowserKind> installedBrowsers, string localAppData, string roamingAppData)
    {
        var result = new List<BrowserSession>();
        foreach (var browser in Enum.GetValues<BrowserKind>())
        {
            if (!installedBrowsers.Contains(browser))
            {
                continue;
            }

            var directory = ProfileDirectory(browser, localAppData, roamingAppData);
            if (IsFirefoxFamily(browser))
            {
                var sessions = DiscoverFirefox(browser, directory);
                result.AddRange(sessions.Count == 0 && browser == BrowserKind.Firefox ? [new BrowserSession(browser, null, null)] : sessions);
            }
            else
            {
                var sessions = DiscoverChromium(browser, directory);
                result.AddRange(sessions.Count == 0 ? [new BrowserSession(browser, null, null)] : sessions);
            }
        }

        return result;
    }

    /// <summary>
    /// The saved session, else the legacy Chrome profile, else (Q96) the first Firefox or Zen session, else "No
    /// browser" (null). Mac: <c>sessions.first</c>; on Windows the Chromium cookies are app-bound encrypted, so a
    /// Chromium session is never picked by default.
    /// </summary>
    // OPEN-QUESTION Q96
    public static BrowserSession? Selected(IReadOnlyList<BrowserSession> sessions, string? selectionId, string? legacyChromeProfileId)
    {
        if (selectionId == NoBrowserSelectionId)
        {
            return null;
        }

        if (selectionId is not null && sessions.FirstOrDefault(s => SelectionId(s) == selectionId) is { } saved)
        {
            return saved;
        }

        if (legacyChromeProfileId is not null
            && sessions.FirstOrDefault(s => s.Browser == BrowserKind.Chrome && s.ProfileId == legacyChromeProfileId) is { } legacy)
        {
            return legacy;
        }

        return sessions.FirstOrDefault(s => IsFirefoxFamily(s.Browser));
    }

    // Foundation localizedStandardCompare: digit runs compare by value, otherwise case-insensitive.
    private sealed class NaturalComparer : IComparer<string?>
    {
        public static readonly NaturalComparer Instance = new();

        public int Compare(string? x, string? y)
        {
            if (x is null || y is null)
            {
                return string.CompareOrdinal(x, y);
            }

            int i = 0, j = 0;
            while (i < x.Length && j < y.Length)
            {
                if (char.IsAsciiDigit(x[i]) && char.IsAsciiDigit(y[j]))
                {
                    var si = i;
                    var sj = j;
                    while (i < x.Length && char.IsAsciiDigit(x[i]))
                    {
                        i++;
                    }

                    while (j < y.Length && char.IsAsciiDigit(y[j]))
                    {
                        j++;
                    }

                    var a = x[si..i].TrimStart('0');
                    var b = y[sj..j].TrimStart('0');
                    var byValue = a.Length != b.Length ? a.Length.CompareTo(b.Length) : string.CompareOrdinal(a, b);
                    if (byValue != 0)
                    {
                        return byValue;
                    }
                }
                else
                {
                    var byChar = string.Compare(x[i].ToString(), y[j].ToString(), StringComparison.OrdinalIgnoreCase);
                    if (byChar != 0)
                    {
                        return byChar;
                    }

                    i++;
                    j++;
                }
            }

            return (x.Length - i).CompareTo(y.Length - j);
        }
    }
}
