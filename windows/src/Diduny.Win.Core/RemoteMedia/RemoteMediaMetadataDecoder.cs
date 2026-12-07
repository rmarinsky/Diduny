using System.Text.Json;
using System.Text.Json.Serialization;
using Diduny.Win.Core.Batches;
using Diduny.Win.Core.Library;

namespace Diduny.Win.Core.RemoteMedia;

// Port of: RemoteCaptionTrack.preferred (Diduny/Core/Services/RemoteMediaService.swift)
public static class RemoteCaptionSelection
{
    /// <summary>Authored tracks first, else automatic; a track matches the original language or a sub-tag of it.</summary>
    public static RemoteCaptionTrack? Preferred(IReadOnlyList<RemoteCaptionTrack> authored, IReadOnlyList<RemoteCaptionTrack> automatic, string? originalLanguageCode) =>
        PreferredTrack(authored, originalLanguageCode) ?? PreferredTrack(automatic, originalLanguageCode);

    private static RemoteCaptionTrack? PreferredTrack(IReadOnlyList<RemoteCaptionTrack> tracks, string? originalLanguageCode)
    {
        if (tracks.Count == 0 || NormalizedLanguage(originalLanguageCode) is not { } original)
        {
            return null;
        }

        return tracks.FirstOrDefault(t =>
        {
            var language = NormalizedLanguage(t.LanguageCode);
            return language == original || (language?.StartsWith(original + "-", StringComparison.Ordinal) ?? false);
        });
    }

    private static string? NormalizedLanguage(string? value)
    {
        if (value is null)
        {
            return null;
        }

        var normalized = value.ToLowerInvariant().Replace('_', '-');
        return normalized.Length == 0 ? null : normalized;
    }
}

// Port of: RemoteMediaMetadata.decodeYTDLPJSON (Diduny/Core/Services/RemoteMediaService.swift)
/// <summary>Decodes <c>yt-dlp --dump-single-json</c> (spec 14 section 7.5). Throws <see cref="RemoteMediaException"/>.</summary>
public static class RemoteMediaMetadataDecoder
{
    private static readonly string[] AudioExtensions = ["m4a", "mp4", "mp3"];

    public static RemoteMediaMetadata DecodeYtDlpJson(ReadOnlySpan<byte> json, YouTubeRemoteMediaSource expectedSource)
    {
        YtDlpPayload payload;
        try
        {
            payload = JsonSerializer.Deserialize(json, YtDlpJsonContext.Default.YtDlpPayload)
                ?? throw new RemoteMediaException(RemoteMediaFailure.MalformedMetadata);
            if (payload.Id is null || payload.Title is null || payload.Duration is null || payload.Formats is null)
            {
                throw new RemoteMediaException(RemoteMediaFailure.MalformedMetadata);
            }
        }
        catch (JsonException)
        {
            throw new RemoteMediaException(RemoteMediaFailure.MalformedMetadata);
        }

        if (payload.Id != expectedSource.MediaId)
        {
            throw new RemoteMediaException(RemoteMediaFailure.SourceIdentityMismatch);
        }

        if (payload.IsLive == true)
        {
            throw new RemoteMediaException(RemoteMediaFailure.UnsupportedLiveStream);
        }

        if (payload.Availability is "premium_only" or "subscriber_only" || payload.Formats.Any(f => f.HasDrm == true))
        {
            throw new RemoteMediaException(RemoteMediaFailure.UnsupportedDrm);
        }

        var duration = payload.Duration.Value;
        if (!double.IsFinite(duration) || duration <= 0)
        {
            throw new RemoteMediaException(RemoteMediaFailure.MalformedMetadata);
        }

        // Swift max(by:) keeps the first of equal maxima.
        YtDlpFormat? best = null;
        foreach (var format in payload.Formats)
        {
            var compatible = format.AudioCodec is not null and not "none"
                && (format.VideoCodec is null or "none")
                && AudioExtensions.Contains(format.Extension.ToLowerInvariant())
                && format.HasDrm != true;
            if (compatible && (best is null || Bitrate(format) > Bitrate(best)))
            {
                best = format;
            }
        }

        if (best is null)
        {
            throw new RemoteMediaException(RemoteMediaFailure.NoAudioOnlyStream);
        }

        var caption = RemoteCaptionSelection.Preferred(
            CaptionTracks(payload.Subtitles, RemoteCaptionKind.Authored),
            CaptionTracks(payload.AutomaticCaptions, RemoteCaptionKind.Automatic),
            payload.OriginalLanguage);

        var source = new RemoteMediaSourceMetadata
        {
            Provider = YouTubeRemoteMediaSource.Provider,
            MediaId = payload.Id,
            CanonicalUrl = expectedSource.CanonicalUrl.AbsoluteUri,
            Title = payload.Title,
            ChannelName = payload.Uploader,
            Description = payload.Description,
        };
        return new RemoteMediaMetadata(source, duration, best.Id, best.FileSize ?? best.ApproximateFileSize, caption);
    }

    private static double Bitrate(YtDlpFormat format) => format.AudioBitrate ?? format.TotalBitrate ?? 0;

    private static List<RemoteCaptionTrack> CaptionTracks(Dictionary<string, List<YtDlpCaption>>? groups, RemoteCaptionKind kind)
    {
        if (groups is null)
        {
            return [];
        }

        var result = new List<RemoteCaptionTrack>();
        foreach (var language in groups.Keys.Order(StringComparer.Ordinal))
        {
            var entries = groups[language];
            if (language == "live_chat")
            {
                continue;
            }

            var entry = entries.FirstOrDefault(e => e.Extension == "vtt") ?? entries.FirstOrDefault();
            if (entry is null)
            {
                continue;
            }

            result.Add(new RemoteCaptionTrack(language, entry.Name ?? language, kind));
        }

        return result;
    }
}

internal sealed class YtDlpPayload
{
    [JsonPropertyName("id")]
    public string? Id { get; set; }

    [JsonPropertyName("title")]
    public string? Title { get; set; }

    [JsonPropertyName("uploader")]
    public string? Uploader { get; set; }

    [JsonPropertyName("description")]
    public string? Description { get; set; }

    [JsonPropertyName("duration")]
    public double? Duration { get; set; }

    [JsonPropertyName("original_language")]
    public string? OriginalLanguage { get; set; }

    [JsonPropertyName("is_live")]
    public bool? IsLive { get; set; }

    [JsonPropertyName("availability")]
    public string? Availability { get; set; }

    [JsonPropertyName("formats")]
    public List<YtDlpFormat>? Formats { get; set; }

    [JsonPropertyName("subtitles")]
    public Dictionary<string, List<YtDlpCaption>>? Subtitles { get; set; }

    [JsonPropertyName("automatic_captions")]
    public Dictionary<string, List<YtDlpCaption>>? AutomaticCaptions { get; set; }
}

internal sealed class YtDlpFormat
{
    [JsonPropertyName("format_id")]
    public required string Id { get; set; }

    [JsonPropertyName("ext")]
    public required string Extension { get; set; }

    [JsonPropertyName("acodec")]
    public string? AudioCodec { get; set; }

    [JsonPropertyName("vcodec")]
    public string? VideoCodec { get; set; }

    [JsonPropertyName("abr")]
    public double? AudioBitrate { get; set; }

    [JsonPropertyName("tbr")]
    public double? TotalBitrate { get; set; }

    [JsonPropertyName("filesize")]
    public long? FileSize { get; set; }

    [JsonPropertyName("filesize_approx")]
    public long? ApproximateFileSize { get; set; }

    [JsonPropertyName("has_drm")]
    public bool? HasDrm { get; set; }
}

internal sealed class YtDlpCaption
{
    [JsonPropertyName("name")]
    public string? Name { get; set; }

    [JsonPropertyName("ext")]
    public string? Extension { get; set; }
}

[JsonSerializable(typeof(YtDlpPayload))]
[JsonSourceGenerationOptions(NumberHandling = JsonNumberHandling.AllowNamedFloatingPointLiterals)]
internal sealed partial class YtDlpJsonContext : JsonSerializerContext;
