using Diduny.Win.Core.Batches;
using Diduny.Win.Core.RemoteMedia;

namespace Diduny.Win.Core.Tests.RemoteMedia;

// Port of: the browser-session tests of YouTubeRemoteMediaSourceTests (DidunyTests/FileTranscriptionBatchServiceTests.swift)
// on fake Windows folders in a temp directory (spec 14 section 7.9). Safari is dropped (no Windows build).
public sealed class BrowserSessionsTests : IDisposable
{
    private readonly string root = Path.Combine(Path.GetTempPath(), "DidunyBrowserSessions-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(root))
        {
            Directory.Delete(root, recursive: true);
        }

        GC.SuppressFinalize(this);
    }

    [Fact]
    public void Chromium_session_discovery_keeps_selected_browser_and_existing_profiles()
    {
        Directory.CreateDirectory(Path.Combine(root, "Default"));
        Directory.CreateDirectory(Path.Combine(root, "Profile 2"));
        Directory.CreateDirectory(Path.Combine(root, "Profile 10"));
        File.WriteAllText(Path.Combine(root, "Local State"), """
            {"profile":{"info_cache":{
              "Profile 10":{"name":"Ten"},
              "Default":{"name":"Roman"},
              "Profile 2":{"name":"Work"},
              "Profile 9":{"name":"Deleted"}
            }}}
            """);

        var sessions = BrowserSessions.DiscoverChromium(BrowserKind.Edge, root);

        Assert.Equal([BrowserKind.Edge, BrowserKind.Edge, BrowserKind.Edge], sessions.Select(s => s.Browser));
        Assert.Equal(["Default", "Profile 2", "Profile 10"], sessions.Select(s => s.ProfileId));
        Assert.Equal(["Roman", "Work", "Ten"], sessions.Select(s => s.ProfileName));
        Assert.Equal(["edge:Default", "edge:Profile 2", "edge:Profile 10"], sessions.Select(BrowserSessions.CookieArgument));
    }

    [Fact]
    public void Chromium_discovery_of_a_missing_or_broken_local_state_is_empty()
    {
        Directory.CreateDirectory(root);
        Assert.Empty(BrowserSessions.DiscoverChromium(BrowserKind.Chrome, root));
        File.WriteAllText(Path.Combine(root, "Local State"), "{not json");
        Assert.Empty(BrowserSessions.DiscoverChromium(BrowserKind.Chrome, root));
    }

    [Fact]
    public void Firefox_session_discovery_supports_zen_profile_paths()
    {
        Directory.CreateDirectory(Path.Combine(root, "Profiles", "current"));
        File.WriteAllText(Path.Combine(root, "profiles.ini"), "[General]\nStartWithLastProfile=1\n\n[Profile0]\nName=Roman\nIsRelative=1\nPath=Profiles/current\n\n[Profile1]\nName=Deleted\nIsRelative=1\nPath=Profiles/deleted\n");

        var sessions = BrowserSessions.DiscoverFirefox(BrowserKind.Zen, root);

        Assert.Equal(["Zen — Roman"], sessions.Select(s => BrowserSessions.DisplayName(s, BrowserSessions.EnglishBrowserName)));
        Assert.Equal(["firefox:" + Path.Combine(root, "Profiles", "current")], sessions.Select(BrowserSessions.CookieArgument));
    }

    [Fact]
    public void Firefox_discovery_supports_absolute_paths()
    {
        var absolute = Path.Combine(root, "elsewhere", "abc.default");
        Directory.CreateDirectory(absolute);
        Directory.CreateDirectory(Path.Combine(root, "ff"));
        File.WriteAllText(Path.Combine(root, "ff", "profiles.ini"), $"[Profile0]\r\nIsRelative=0\r\nPath={absolute}\r\n");

        var session = Assert.Single(BrowserSessions.DiscoverFirefox(BrowserKind.Firefox, Path.Combine(root, "ff")));

        Assert.Equal(absolute, session.ProfileId);
        Assert.Equal("abc.default", session.ProfileName);
    }

    [Fact]
    public void Browser_session_discovery_lists_profiles_for_installed_browsers()
    {
        var local = Path.Combine(root, "Local");
        var roaming = Path.Combine(root, "Roaming");
        foreach (var (browser, profileName) in new[] { (BrowserKind.Chrome, "Roman"), (BrowserKind.Edge, "Work") })
        {
            var directory = BrowserSessions.ProfileDirectory(browser, local, roaming);
            Directory.CreateDirectory(Path.Combine(directory, "Default"));
            File.WriteAllText(Path.Combine(directory, "Local State"), "{\"profile\":{\"info_cache\":{\"Default\":{\"name\":\"" + profileName + "\"}}}}");
        }

        var zen = BrowserSessions.ProfileDirectory(BrowserKind.Zen, local, roaming);
        Directory.CreateDirectory(Path.Combine(zen, "Profiles", "current"));
        File.WriteAllText(Path.Combine(zen, "profiles.ini"), "[Profile0]\nName=Default\nIsRelative=1\nPath=Profiles/current");

        var sessions = BrowserSessions.Discover(new HashSet<BrowserKind> { BrowserKind.Chrome, BrowserKind.Edge, BrowserKind.Brave, BrowserKind.Firefox, BrowserKind.Zen }, local, roaming);

        Assert.Equal(
            ["Brave", "Google Chrome — Roman", "Microsoft Edge — Work", "Firefox", "Zen — Default"],
            sessions.Select(s => BrowserSessions.DisplayName(s, BrowserSessions.EnglishBrowserName)));
        Assert.Equal(Path.Combine(local, "Google", "Chrome", "User Data"), BrowserSessions.ProfileDirectory(BrowserKind.Chrome, local, roaming));
        Assert.Equal(Path.Combine(roaming, "Mozilla", "Firefox"), BrowserSessions.ProfileDirectory(BrowserKind.Firefox, local, roaming));
    }

    [Fact]
    public void Zen_with_no_profiles_and_browsers_not_installed_give_nothing()
    {
        Assert.Empty(BrowserSessions.Discover(new HashSet<BrowserKind> { BrowserKind.Zen }, Path.Combine(root, "L"), Path.Combine(root, "R")));
        Assert.Empty(BrowserSessions.Discover(new HashSet<BrowserKind>(), Path.Combine(root, "L"), Path.Combine(root, "R")));
    }

    [Fact]
    public void Browser_session_selection_prefers_saved_session_and_falls_back_to_legacy_chrome_profile()
    {
        var chrome = new BrowserSession(BrowserKind.Chrome, "Default", "Roman");
        var edge = new BrowserSession(BrowserKind.Edge, "Default", "Work");
        BrowserSession[] sessions = [chrome, edge];

        Assert.Equal(edge, BrowserSessions.Selected(sessions, BrowserSessions.SelectionId(edge), null));
        Assert.Equal(chrome, BrowserSessions.Selected(sessions, null, "Default"));
        Assert.Equal("edge|Default", BrowserSessions.SelectionId(edge));
        Assert.Equal("firefox|", BrowserSessions.SelectionId(new BrowserSession(BrowserKind.Firefox, null, null)));
    }

    // Q96: "No browser" when nothing is saved and no Firefox-family session exists; a saved "none|" stays.
    [Fact]
    public void Default_is_the_first_firefox_family_session_else_no_browser()
    {
        var chrome = new BrowserSession(BrowserKind.Chrome, "Default", "Roman");
        var firefox = new BrowserSession(BrowserKind.Firefox, @"C:\p", "Me");

        Assert.Null(BrowserSessions.Selected([chrome], null, null));
        Assert.Equal(firefox, BrowserSessions.Selected([chrome, firefox], null, null));
        Assert.Equal(firefox, BrowserSessions.Selected([chrome, firefox], "brave|Gone", null));
        Assert.Null(BrowserSessions.Selected([chrome, firefox], BrowserSessions.NoBrowserSelectionId, "Default"));
        Assert.Equal(BrowserSessions.NoBrowserSelectionId, BrowserSessions.SelectionId(null));
    }

    [Fact]
    public void Browser_launch_arguments_keep_exact_profile_and_video_without_shell_expansion()
    {
        var url = YouTubeUrls.Normalize("https://youtu.be/dQw4w9WgXcQ").CanonicalUrl;
        foreach (var browser in new[] { BrowserKind.Chrome, BrowserKind.Edge, BrowserKind.Brave })
        {
            Assert.Equal(["--profile-directory=Profile 2", "--new-window", url.AbsoluteUri], BrowserSessions.LaunchArguments(new BrowserSession(browser, "Profile 2", null), url));
            Assert.Equal(["--new-window", url.AbsoluteUri], BrowserSessions.LaunchArguments(new BrowserSession(browser, null, null), url));
        }

        foreach (var browser in new[] { BrowserKind.Firefox, BrowserKind.Zen })
        {
            Assert.Equal(["--no-remote", "--profile", @"C:\Profile $(test) & x", "--new-tab", url.AbsoluteUri], BrowserSessions.LaunchArguments(new BrowserSession(browser, @"C:\Profile $(test) & x", null), url));
        }
    }

    [Fact]
    public void Raw_values_and_cookie_sources_are_the_mac_ones()
    {
        Assert.Equal(["brave", "chrome", "edge", "firefox", "zen"], Enum.GetValues<BrowserKind>().Select(BrowserSessions.RawValue));
        Assert.Equal("firefox", BrowserSessions.CookieSource(BrowserKind.Zen));
        Assert.Equal(BrowserKind.Edge, BrowserSessions.ParseRawValue("edge"));
        Assert.Null(BrowserSessions.ParseRawValue("safari"));
        Assert.Equal("Remote_BrowserChrome", RemoteMessageKeys.BrowserName(BrowserKind.Chrome));
    }
}
