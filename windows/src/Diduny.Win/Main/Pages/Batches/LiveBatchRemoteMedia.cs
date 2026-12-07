using System.Globalization;
using Diduny.Win.Core.Batches;
using Diduny.Win.Core.Logging;
using Diduny.Win.Core.RemoteMedia;
using Diduny.Win.Core.Settings;
using Diduny.Win.Native.RemoteMedia;

namespace Diduny.Win.Main.Pages.Batches;

/// <summary>
/// P9 integration: the batch UI's <see cref="IBatchRemoteMedia"/> on S2's URL rules (<see cref="YouTubeUrls"/>), browser
/// sessions (<see cref="BrowserSessions"/>, <see cref="BrowserLauncher"/>) and runtime manager, with the two settings
/// of spec 14 section 15.1. Errors are the translated <c>Remote_*</c> texts. No logic of its own.
/// </summary>
public sealed class LiveBatchRemoteMedia(SettingsStore settings, RemoteMediaRuntimeManager runtime, Func<string, string> localize) : IBatchRemoteMedia
{
    private IReadOnlyList<BrowserSession>? found;

    /// <summary>The sessions found at the last refresh; the first look happens on first use.</summary>
    public IReadOnlyList<BrowserSession> Found => found ??= BrowserLauncher.Discover();

    /// <summary>"No browser (public videos only)" first (OPEN-QUESTION Q96), then each browser profile.</summary>
    public IReadOnlyList<BrowserSessionOption> Sessions =>
    [
        new BrowserSessionOption(BrowserSessions.NoBrowserSelectionId, localize(RemoteMessageKeys.NoBrowser)),
        .. Found.Select(s => new BrowserSessionOption(BrowserSessions.SelectionId(s), BrowserSessions.DisplayName(s, b => localize(RemoteMessageKeys.BrowserName(b))))),
    ];

    public string? SelectedSessionId
    {
        get => BrowserSessions.SelectionId(Selected);
        set => settings.SelectedBrowserSessionId = value;
    }

    /// <summary>The session the YouTube work uses (null: public access). Port of: the Mac's selected browser session.</summary>
    public BrowserSession? Selected => BrowserSessions.Selected(Found, settings.SelectedBrowserSessionId, settings.SelectedChromeProfileId);

    public bool RightsAcknowledged
    {
        get => settings.RemoteMediaRightsAcknowledged;
        set => settings.RemoteMediaRightsAcknowledged = value;
    }

    public string? RuntimeDownloadSize => runtime.Installed is null && runtime.DownloadBytes > 0 ? MegabytesText(runtime.DownloadBytes) : null;

    public void RefreshSessions() => found = BrowserLauncher.Discover();

    public IReadOnlyList<YouTubeRemoteMediaSource> NormalizeBatch(string text)
    {
        try
        {
            return YouTubeUrls.NormalizeBatch(text);
        }
        catch (YouTubeUrlException ex)
        {
            throw new FormatException(localize(ex.MessageKey), ex);
        }
    }

    public UrlValidation ValidateBatch(string text, IReadOnlySet<string> excludingMediaIds)
    {
        var result = YouTubeUrls.ValidateBatch(text, excludingMediaIds);
        return new UrlValidation(result.Sources, result.DuplicateCount, result.InvalidValues);
    }

    public string? OpenYouTube(string sessionId, Uri url)
    {
        var session = sessionId == BrowserSessions.NoBrowserSelectionId ? null : Found.FirstOrDefault(s => BrowserSessions.SelectionId(s) == sessionId);
        if (session is null && sessionId != BrowserSessions.NoBrowserSelectionId)
        {
            return localize(RemoteMessageKeys.BrowserUnavailable);
        }

        try
        {
            BrowserLauncher.OpenYouTube(session, url);
            return null;
        }
        catch (BrowserOpenException ex)
        {
            Log.Ui.Info($"open youtube refused error={ex.Error}");
            return localize(ex.MessageKey);
        }
    }

    /// <summary>Decimal megabytes, as the model sizes ("38 MB").</summary>
    internal static string MegabytesText(long bytes) =>
        Math.Max(1, (long)Math.Round(bytes / 1_000_000d, MidpointRounding.AwayFromZero)).ToString(CultureInfo.InvariantCulture) + " MB";
}
