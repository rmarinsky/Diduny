using Diduny.Win.Core.Batches;

namespace Diduny.Win.Core.RemoteMedia;

// Port of: YouTubeRemoteMediaSource.ValidationError (Diduny/Core/Services/RemoteMediaService.swift)
public enum YouTubeUrlError { MalformedUrl, UnsupportedProvider, Playlist, MissingVideoId }

public sealed class YouTubeUrlException(YouTubeUrlError error) : Exception(error.ToString())
{
    public YouTubeUrlError Error { get; } = error;

    /// <summary>The .resw key of the message (spec 14 section 7.1).</summary>
    public string MessageKey => Error switch
    {
        YouTubeUrlError.MalformedUrl => RemoteMessageKeys.UrlMalformed,
        YouTubeUrlError.UnsupportedProvider => RemoteMessageKeys.UrlUnsupportedProvider,
        YouTubeUrlError.Playlist => RemoteMessageKeys.UrlPlaylist,
        _ => RemoteMessageKeys.UrlMissingVideoId,
    };
}

// Port of: YouTubeRemoteMediaSource.BatchValidation
public sealed record YouTubeBatchValidation(IReadOnlyList<YouTubeRemoteMediaSource> Sources, int DuplicateCount, IReadOnlyList<string> InvalidValues);

// Port of: YouTubeRemoteMediaSource.normalize, normalizeBatch, validateBatch, isValidVideoID
// (Diduny/Core/Services/RemoteMediaService.swift). The record itself is in BatchContracts.cs (spec 14 section 17).
/// <summary>The YouTube URL rules of spec 14 section 7.1.</summary>
public static class YouTubeUrls
{
    private static readonly char[] Whitespace = [' ', '\t', '\n', '\r', '\v', '\f', '\u00A0', '\u2028', '\u2029', '\u0085'];

    public static Uri CanonicalUrl(string mediaId) => new("https://www.youtube.com/watch?v=" + mediaId);

    public static YouTubeRemoteMediaSource Normalize(string rawValue)
    {
        var trimmed = rawValue.Trim();
        if (!Uri.TryCreate(trimmed, UriKind.Absolute, out var url)
            || !string.Equals(url.Scheme, "https", StringComparison.OrdinalIgnoreCase)
            || string.IsNullOrEmpty(url.Host))
        {
            throw new YouTubeUrlException(YouTubeUrlError.MalformedUrl);
        }

        var host = url.Host.ToLowerInvariant();
        var path = url.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries);
        string? mediaId;
        switch (host)
        {
            case "youtu.be" or "www.youtu.be":
                mediaId = path.FirstOrDefault();
                break;
            case "youtube.com" or "www.youtube.com" or "m.youtube.com" or "music.youtube.com":
                var first = path.FirstOrDefault();
                if (first == "playlist")
                {
                    throw new YouTubeUrlException(YouTubeUrlError.Playlist);
                }

                if (first == "watch" || path.Length == 0)
                {
                    mediaId = QueryValue(url.Query, "v");
                }
                else if (first is "shorts" or "embed" or "live")
                {
                    mediaId = path.Skip(1).FirstOrDefault();
                }
                else
                {
                    mediaId = null;
                }

                break;
            default:
                throw new YouTubeUrlException(YouTubeUrlError.UnsupportedProvider);
        }

        if (mediaId is null || !IsValidVideoId(mediaId))
        {
            throw new YouTubeUrlException(YouTubeUrlError.MissingVideoId);
        }

        return new YouTubeRemoteMediaSource(mediaId, CanonicalUrl(mediaId));
    }

    /// <summary>Composer: split on any whitespace, throw on the first bad value, drop repeats silently.</summary>
    public static IReadOnlyList<YouTubeRemoteMediaSource> NormalizeBatch(string rawValue)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var result = new List<YouTubeRemoteMediaSource>();
        foreach (var value in rawValue.Split(Whitespace, StringSplitOptions.RemoveEmptyEntries))
        {
            var source = Normalize(value);
            if (seen.Add(source.MediaId))
            {
                result.Add(source);
            }
        }

        return result;
    }

    /// <summary>Inspector: one URL per line; counts valid, duplicate (also against <paramref name="excludingMediaIds"/>) and invalid lines.</summary>
    public static YouTubeBatchValidation ValidateBatch(string rawValue, IReadOnlySet<string>? excludingMediaIds = null)
    {
        var seen = new HashSet<string>(excludingMediaIds ?? new HashSet<string>(), StringComparer.Ordinal);
        var sources = new List<YouTubeRemoteMediaSource>();
        var invalid = new List<string>();
        var duplicates = 0;
        foreach (var line in rawValue.Split(['\n', '\r', '\v', '\f', '\u2028', '\u2029', '\u0085']))
        {
            var value = line.Trim();
            if (value.Length == 0)
            {
                continue;
            }

            try
            {
                var source = Normalize(value);
                if (seen.Add(source.MediaId))
                {
                    sources.Add(source);
                }
                else
                {
                    duplicates++;
                }
            }
            catch (YouTubeUrlException)
            {
                invalid.Add(value);
            }
        }

        return new YouTubeBatchValidation(sources, duplicates, invalid);
    }

    public static bool IsValidVideoId(string value) =>
        value.Length == 11 && value.All(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '-');

    // URLComponents.queryItems: the first item named so, percent-decoded.
    private static string? QueryValue(string query, string name)
    {
        foreach (var part in query.TrimStart('?').Split('&'))
        {
            var separator = part.IndexOf('=', StringComparison.Ordinal);
            var key = separator < 0 ? part : part[..separator];
            if (Uri.UnescapeDataString(key) == name)
            {
                return separator < 0 ? null : Uri.UnescapeDataString(part[(separator + 1)..]);
            }
        }

        return null;
    }
}
