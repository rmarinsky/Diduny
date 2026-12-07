using System.Text.RegularExpressions;
using Diduny.Win.Core.Batches;

namespace Diduny.Win.Main.Pages.Batches;

/// <summary>
/// P9 S3 stand-in for S2's URL rules and browser sessions (spec 14 sections 7.1, 7.4): the URL rules in short, one
/// "No browser" session (OPEN-QUESTION Q96), settings in memory. Error texts are the Mac English ones. Demo only
/// (<c>--main-demo</c>); the app uses <see cref="LiveBatchRemoteMedia"/>.
/// </summary>
public sealed partial class FakeBatchRemoteMedia(string noBrowserName, string? runtimeSize = null) : IBatchRemoteMedia
{
    public const string NoBrowserId = "none|";

    private static readonly HashSet<string> WatchHosts = new(StringComparer.OrdinalIgnoreCase) { "youtube.com", "www.youtube.com", "m.youtube.com", "music.youtube.com" };

    public IReadOnlyList<BrowserSessionOption> Sessions { get; private set; } = [new BrowserSessionOption(NoBrowserId, noBrowserName)];

    public string? SelectedSessionId { get; set; } = NoBrowserId;

    public bool RightsAcknowledged { get; set; }

    public string? RuntimeDownloadSize { get; } = runtimeSize;

    public void RefreshSessions() => Sessions = [new BrowserSessionOption(NoBrowserId, noBrowserName)];

    public string? OpenYouTube(string sessionId, Uri url)
    {
        // The system default browser (Q96 "No browser").
        _ = Windows.System.Launcher.LaunchUriAsync(url);
        return null;
    }

    public IReadOnlyList<YouTubeRemoteMediaSource> NormalizeBatch(string text)
    {
        var sources = new List<YouTubeRemoteMediaSource>();
        foreach (var value in text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
        {
            var source = Parse(value, out var error) ?? throw new FormatException(error);
            if (sources.All(s => s.MediaId != source.MediaId))
            {
                sources.Add(source);
            }
        }

        return sources;
    }

    public UrlValidation ValidateBatch(string text, IReadOnlySet<string> excludingMediaIds)
    {
        var sources = new List<YouTubeRemoteMediaSource>();
        var invalid = new List<string>();
        var duplicates = 0;
        foreach (var line in text.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (Parse(line, out _) is not { } source)
            {
                invalid.Add(line);
            }
            else if (excludingMediaIds.Contains(source.MediaId) || sources.Any(s => s.MediaId == source.MediaId))
            {
                duplicates++;
            }
            else
            {
                sources.Add(source);
            }
        }

        return new UrlValidation(sources, duplicates, invalid);
    }

    private static YouTubeRemoteMediaSource? Parse(string value, out string error)
    {
        error = "Enter a valid HTTPS YouTube URL.";
        if (!Uri.TryCreate(value.Trim(), UriKind.Absolute, out var url) || url.Scheme != Uri.UriSchemeHttps)
        {
            return null;
        }

        var parts = url.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries);
        string? id;
        if (url.Host is "youtu.be" or "www.youtu.be")
        {
            id = parts.FirstOrDefault();
        }
        else if (WatchHosts.Contains(url.Host))
        {
            if (parts.FirstOrDefault() == "playlist")
            {
                error = "YouTube playlists are not supported. Add individual video URLs instead.";
                return null;
            }

            id = parts.Length == 0 || parts[0] == "watch"
                ? System.Web.HttpUtility.ParseQueryString(url.Query)["v"]
                : parts.Length > 1 && parts[0] is "shorts" or "embed" or "live" ? parts[1] : null;
        }
        else
        {
            error = "Only YouTube URLs are supported.";
            return null;
        }

        if (id is null || !VideoId().IsMatch(id))
        {
            error = "This YouTube URL does not identify a supported video.";
            return null;
        }

        return new YouTubeRemoteMediaSource(id, new Uri("https://www.youtube.com/watch?v=" + id));
    }

    [GeneratedRegex("^[A-Za-z0-9_-]{11}$")]
    private static partial Regex VideoId();
}
