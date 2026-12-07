using System.Text.Json;
using Velopack.Sources;

namespace Diduny.Win.Services;

/// <summary>
/// A <see cref="GithubSource"/> that finds the Windows releases among the Mac releases of the same repo.
/// The stock source reads only the 10 newest releases (<c>per_page=10&amp;page=1</c>), and the Mac app makes a
/// <c>v*</c> release on each merged PR, so 10 Mac releases would hide every <c>win-v*</c> release. This source
/// pages through up to <see cref="MaxPages"/> pages of <see cref="PerPage"/> releases and keeps only the releases
/// that carry a Velopack Windows index (<c>releases.win-*.json</c>, from <c>vpk pack --channel win-x64|win-arm64</c>).
/// </summary>
public sealed class WindowsGithubSource(string repoUrl, bool prerelease, IFileDownloader? downloader = null)
    : GithubSource(repoUrl, accessToken: null, prerelease, downloader)
{
    public const int PerPage = 100;
    public const int MaxPages = 3;

    /// <summary>The stock source checks 10 releases; keep the same cost for the index downloads.</summary>
    public const int MaxWindowsReleases = 10;

    public static bool IsWindowsRelease(GithubRelease release) =>
        release.Assets?.Any(a => a.Name is { } name
            && name.StartsWith("releases.win-", StringComparison.Ordinal)
            && name.EndsWith(".json", StringComparison.Ordinal)) == true;

    protected override async Task<GithubRelease[]> GetReleases(bool includePrereleases)
    {
        var found = new List<GithubRelease>();
        for (var page = 1; page <= MaxPages && found.Count < MaxWindowsReleases; page++)
        {
            var url = new Uri(GetApiBaseUrl(RepoUri), $"repos{RepoUri.AbsolutePath}/releases?per_page={PerPage}&page={page}");
            var json = await Downloader.DownloadString(url.ToString(), GetRequestHeaders("application/json"));
            var releases = JsonSerializer.Deserialize<GithubRelease[]>(json) ?? [];
            found.AddRange(releases.Where(r => (includePrereleases || !r.Prerelease) && IsWindowsRelease(r)));
            if (releases.Length < PerPage)
            {
                break;
            }
        }

        return [.. found.Take(MaxWindowsReleases)];
    }
}
