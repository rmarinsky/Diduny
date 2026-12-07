using System.Globalization;
using Diduny.Win.Core.Batches;

namespace Diduny.Win.Core.RemoteMedia;

// Port of: BundledRemoteMediaExtractor.metadataArguments, downloadArguments, commonArguments, the caption arguments of
// retrieveCaption, removingBrowserSession and reportProgress (Diduny/Core/Services/RemoteMediaService.swift)
/// <summary>
/// The yt-dlp command lines of spec 14 section 7.5. A null session runs without <c>--cookies-from-browser</c>
/// (Windows "No browser", Q96). Arguments are a list for <c>ProcessStartInfo.ArgumentList</c>, never a shell line.
/// </summary>
public static class YtDlpArguments
{
    public const string ProgressPrefix = "diduny-progress:";

    public const string ProgressTemplate =
        "download:diduny-progress:%(progress.downloaded_bytes)s:%(progress.total_bytes)s:%(progress.total_bytes_estimate)s";

    public static List<string> Common(BrowserSession? session, string jsRuntimePath)
    {
        List<string> arguments = ["--no-config", "--no-playlist", "--no-warnings", "--js-runtimes", "quickjs:" + jsRuntimePath];
        if (session is not null)
        {
            arguments.Add("--cookies-from-browser");
            arguments.Add(BrowserSessions.CookieArgument(session));
        }

        return arguments;
    }

    public static List<string> Metadata(YouTubeRemoteMediaSource source, BrowserSession? session, string jsRuntimePath)
    {
        var arguments = Common(session, jsRuntimePath);
        arguments.AddRange(["--skip-download", "--dump-single-json", source.CanonicalUrl.AbsoluteUri]);
        return arguments;
    }

    public static List<string> Caption(YouTubeRemoteMediaSource source, RemoteCaptionTrack track, BrowserSession? session, string jsRuntimePath, string outputTemplate)
    {
        var arguments = Common(session, jsRuntimePath);
        arguments.AddRange(
        [
            "--skip-download",
            track.Kind == RemoteCaptionKind.Authored ? "--write-subs" : "--write-auto-subs",
            "--sub-langs", track.LanguageCode,
            "--sub-format", "vtt",
            "--output", outputTemplate,
            source.CanonicalUrl.AbsoluteUri,
        ]);
        return arguments;
    }

    public static List<string> Download(YouTubeRemoteMediaSource source, BrowserSession? session, string jsRuntimePath, string audioFormatId, string outputTemplate)
    {
        var arguments = Common(session, jsRuntimePath);
        arguments.AddRange(
        [
            "--newline",
            "--progress",
            "--progress-template", ProgressTemplate,
            "--format", audioFormatId,
            "--output", outputTemplate,
            source.CanonicalUrl.AbsoluteUri,
        ]);
        return arguments;
    }

    /// <summary>The same arguments without <c>--cookies-from-browser</c> (public access), or null when there was none.</summary>
    public static List<string>? RemovingBrowserSession(IReadOnlyList<string> arguments)
    {
        var index = arguments.ToList().IndexOf("--cookies-from-browser");
        if (index < 0 || index + 1 >= arguments.Count)
        {
            return null;
        }

        var result = arguments.ToList();
        result.RemoveRange(index, 2);
        return result;
    }

    /// <summary>Progress lines <c>diduny-progress:&lt;downloaded&gt;:&lt;total&gt;:&lt;estimate&gt;</c>; total, else the estimate.</summary>
    public static IEnumerable<RemoteDownloadProgress> ParseProgress(string text)
    {
        foreach (var line in text.Split(["\r\n", "\n", "\r"], StringSplitOptions.None))
        {
            if (!line.StartsWith(ProgressPrefix, StringComparison.Ordinal))
            {
                continue;
            }

            var parts = line.Split(':');
            if (parts.Length != 4 || !long.TryParse(parts[1], NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var downloaded))
            {
                continue;
            }

            long? total = long.TryParse(parts[2], NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var t) ? t
                : long.TryParse(parts[3], NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var e) ? e : null;
            yield return new RemoteDownloadProgress(downloaded, total);
        }
    }

    /// <summary>The downloaded audio: the one file not ending in json, vtt, part or ytdl.</summary>
    public static bool IsAudioOutput(string fileName)
    {
        var extension = Path.GetExtension(fileName).TrimStart('.').ToLowerInvariant();
        return extension is not ("json" or "vtt" or "part" or "ytdl");
    }
}

// Port of: BundledRemoteMediaExtractor.classifyFailure and isBrowserCookieDatabaseFailure
/// <summary>The failure class of a yt-dlp stderr (spec 14 section 7.7). The text is never logged.</summary>
public static class YtDlpFailureClassifier
{
    public static bool IsBrowserCookieDatabaseFailure(string stderr)
    {
        var message = stderr.ToLowerInvariant();
        return message.Contains("no such table: meta", StringComparison.Ordinal)
            || message.Contains("no such table: cookies", StringComparison.Ordinal)
            || message.Contains("could not copy chrome cookie database", StringComparison.Ordinal)
            || message.Contains("failed to load cookies", StringComparison.Ordinal)
            || (message.Contains("could not find", StringComparison.Ordinal) && message.Contains("cookies database", StringComparison.Ordinal))
            || (message.Contains("cookie", StringComparison.Ordinal)
                && (message.Contains("failed to decrypt", StringComparison.Ordinal)
                    || message.Contains("permission denied", StringComparison.Ordinal)
                    || message.Contains("operation not permitted", StringComparison.Ordinal)
                    || message.Contains("database is locked", StringComparison.Ordinal)));
    }

    public static RemoteMediaFailure Classify(string stderr)
    {
        var message = stderr.ToLowerInvariant();
        if (message.Contains("private video", StringComparison.Ordinal)
            || message.Contains("video unavailable", StringComparison.Ordinal)
            || message.Contains("not available in your country", StringComparison.Ordinal)
            || message.Contains("has been removed", StringComparison.Ordinal))
        {
            return RemoteMediaFailure.SourceUnavailable;
        }

        if (IsBrowserCookieDatabaseFailure(stderr)
            || (message.Contains("could not find", StringComparison.Ordinal) && message.Contains("cookies", StringComparison.Ordinal)))
        {
            return RemoteMediaFailure.BrowserCookiesUnavailable;
        }

        if (message.Contains("not a bot", StringComparison.Ordinal) || message.Contains("confirm you’re not", StringComparison.Ordinal))
        {
            return RemoteMediaFailure.BotVerificationRequired;
        }

        if (message.Contains("sign in", StringComparison.Ordinal) || message.Contains("login required", StringComparison.Ordinal))
        {
            return RemoteMediaFailure.AuthorizationRequired;
        }

        if (message.Contains("unsupported url", StringComparison.Ordinal)
            || (message.Contains("extractor", StringComparison.Ordinal) && message.Contains("update", StringComparison.Ordinal)))
        {
            return RemoteMediaFailure.ExtractorOutdated;
        }

        return RemoteMediaFailure.AcquisitionFailed;
    }
}
