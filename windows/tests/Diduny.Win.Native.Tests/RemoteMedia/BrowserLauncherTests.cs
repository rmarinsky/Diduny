using Diduny.Win.Core.Batches;
using Diduny.Win.Core.RemoteMedia;
using Diduny.Win.Native.RemoteMedia;

namespace Diduny.Win.Native.Tests.RemoteMedia;

// Port of: BrowserSession.openYouTube rules (Diduny/Core/Services/RemoteMediaService.swift) with fake exe lookups.
// Nothing is started; no real browser profile is read.
public sealed class BrowserLauncherTests
{
    private static readonly Uri Url = YouTubeUrls.Normalize("https://youtu.be/dQw4w9WgXcQ").CanonicalUrl;

    private static string? Installed(BrowserKind browser) => browser == BrowserKind.Brave ? null : @"C:\Apps\" + BrowserLauncher.ExecutableName(browser);

    [Fact]
    public void No_browser_opens_the_url_in_the_default_browser()
    {
        var launch = BrowserLauncher.Resolve(null, Url, Installed, _ => false);

        Assert.Null(launch.Executable);
        Assert.Equal("https://www.youtube.com/watch?v=dQw4w9WgXcQ", launch.Url);
    }

    [Fact]
    public void Chromium_starts_its_exe_with_the_profile_directory()
    {
        var launch = BrowserLauncher.Resolve(new BrowserSession(BrowserKind.Edge, "Profile 2", "Work"), Url, Installed, _ => false);

        Assert.Equal(@"C:\Apps\msedge.exe", launch.Executable);
        Assert.Equal(["--profile-directory=Profile 2", "--new-window", Url.AbsoluteUri], launch.Arguments);
    }

    [Fact]
    public void Firefox_with_a_profile_must_be_closed_first_and_a_missing_browser_is_unavailable()
    {
        var firefox = new BrowserSession(BrowserKind.Firefox, @"C:\Profiles\me", "Me");

        Assert.Equal(BrowserOpenError.CloseFirefoxFirst, Assert.Throws<BrowserOpenException>(() => BrowserLauncher.Resolve(firefox, Url, Installed, b => b == BrowserKind.Firefox)).Error);
        Assert.Equal(["--no-remote", "--profile", @"C:\Profiles\me", "--new-tab", Url.AbsoluteUri], BrowserLauncher.Resolve(firefox, Url, Installed, _ => false).Arguments);
        Assert.Equal(["--new-tab", Url.AbsoluteUri], BrowserLauncher.Resolve(new BrowserSession(BrowserKind.Firefox, null, null), Url, Installed, _ => true).Arguments);

        var gone = Assert.Throws<BrowserOpenException>(() => BrowserLauncher.Resolve(new BrowserSession(BrowserKind.Brave, null, null), Url, Installed, _ => false));
        Assert.Equal(BrowserOpenError.BrowserUnavailable, gone.Error);
        Assert.Equal(RemoteMessageKeys.BrowserUnavailable, gone.MessageKey);
    }

    [Fact]
    public void Installed_browsers_are_the_ones_with_an_exe()
    {
        Assert.Equal([BrowserKind.Chrome, BrowserKind.Edge, BrowserKind.Firefox, BrowserKind.Zen], BrowserLauncher.InstalledBrowsers(Installed).Order());
        Assert.Equal(["brave.exe", "chrome.exe", "msedge.exe", "firefox.exe", "zen.exe"], Enum.GetValues<BrowserKind>().Select(BrowserLauncher.ExecutableName));
    }
}
