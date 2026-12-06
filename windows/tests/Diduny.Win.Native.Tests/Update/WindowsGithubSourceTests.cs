using System.Text.Json;
using Diduny.Win.Services;
using Velopack.Logging;
using Velopack.Sources;

namespace Diduny.Win.Native.Tests.Update;

/// <summary>
/// The Mac app publishes v* releases in the same repo. The update check must still find the win-v* releases
/// behind them, and must never read a Mac release as a Windows one.
/// </summary>
public sealed class WindowsGithubSourceTests
{
    private const string Repo = "https://github.com/rmarinsky/Diduny";

    [Fact]
    public async Task FindsWindowsReleaseBehindMoreThanOnePageOfMacReleases()
    {
        // Page 1: 100 Mac releases (more than the stock source's 10). Page 2: the Windows release, then a Mac one.
        var page1 = Enumerable.Range(0, WindowsGithubSource.PerPage).Select(i => MacRelease($"v1.{i}.0")).ToArray();
        var page2 = new[] { WindowsRelease("win-v1.0.0", "win-x64"), MacRelease("v0.9.0") };
        var downloader = new FakeDownloader(page1, page2);
        var source = new WindowsGithubSource(Repo, prerelease: false, downloader);

        var feed = await source.GetReleaseFeed(NullVelopackLogger.Instance, null, "win-x64");

        Assert.Single(feed.Assets);
        Assert.Equal("1.0.0", feed.Assets[0].Version.ToString());
        Assert.Equal(
            ["https://api.github.com/repos/rmarinsky/Diduny/releases?per_page=100&page=1",
             "https://api.github.com/repos/rmarinsky/Diduny/releases?per_page=100&page=2"],
            downloader.ListUrls);
        Assert.Equal(["https://example.test/win-v1.0.0/releases.win-x64.json"], downloader.IndexUrls);
    }

    [Fact]
    public async Task SkipsPrereleasesWhenStableOnly()
    {
        var downloader = new FakeDownloader([WindowsRelease("win-v1.1.0", "win-x64", prerelease: true)]);
        var source = new WindowsGithubSource(Repo, prerelease: false, downloader);

        var feed = await source.GetReleaseFeed(NullVelopackLogger.Instance, null, "win-x64");

        Assert.Empty(feed.Assets);
        Assert.Empty(downloader.IndexUrls);
    }

    [Fact]
    public void MacReleaseIsNotAWindowsRelease()
    {
        Assert.False(WindowsGithubSource.IsWindowsRelease(MacRelease("v1.2.3")));
        Assert.True(WindowsGithubSource.IsWindowsRelease(WindowsRelease("win-v1.0.0", "win-arm64")));
    }

    private static GithubRelease MacRelease(string tag) => new()
    {
        Name = $"Diduny {tag}",
        Assets = [Asset(tag, $"Diduny-{tag[1..]}.dmg"), Asset(tag, "whats-new.gif")],
    };

    private static GithubRelease WindowsRelease(string tag, string channel, bool prerelease = false) => new()
    {
        Name = $"Diduny for Windows {tag}",
        Prerelease = prerelease,
        Assets = [Asset(tag, $"releases.{channel}.json"), Asset(tag, $"Diduny-{tag[5..]}-{channel}-full.nupkg")],
    };

    private static GithubReleaseAsset Asset(string tag, string name) => new()
    {
        Name = name,
        BrowserDownloadUrl = $"https://example.test/{tag}/{name}",
    };

    private sealed class FakeDownloader(params GithubRelease[][] pages) : IFileDownloader
    {
        public List<string> ListUrls { get; } = [];

        public List<string> IndexUrls { get; } = [];

        public Task<string> DownloadString(string url, IDictionary<string, string>? headers = null, double timeout = 30)
        {
            ListUrls.Add(url);
            var page = ListUrls.Count;
            return Task.FromResult(JsonSerializer.Serialize(page <= pages.Length ? pages[page - 1] : []));
        }

        public Task<byte[]> DownloadBytes(string url, IDictionary<string, string>? headers = null, double timeout = 30)
        {
            IndexUrls.Add(url);
            var tag = url.Split('/')[3];
            var channel = url.Split('/')[4]["releases.".Length..^".json".Length];
            var index = $$"""{"Assets":[{"PackageId":"Diduny","Version":"{{tag[5..]}}","Type":"Full","FileName":"Diduny-{{tag[5..]}}-{{channel}}-full.nupkg","SHA1":"00","SHA256":"00","Size":1}]}""";
            return Task.FromResult(System.Text.Encoding.UTF8.GetBytes(index));
        }

        public Task DownloadFile(string url, string targetFile, Action<int> progress, IDictionary<string, string>? headers = null, double timeout = 30, CancellationToken cancelToken = default) =>
            throw new NotSupportedException();
    }
}
