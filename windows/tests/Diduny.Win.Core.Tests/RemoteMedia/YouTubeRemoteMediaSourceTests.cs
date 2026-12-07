using System.Text;
using Diduny.Win.Core.Batches;
using Diduny.Win.Core.Library;
using Diduny.Win.Core.RemoteMedia;

namespace Diduny.Win.Core.Tests.RemoteMedia;

// Port of: YouTubeRemoteMediaSourceTests (DidunyTests/FileTranscriptionBatchServiceTests.swift). Dropped:
// test_browserDataIsBlockedWhenMacOSDeniesReadingItsLocalState (macOS privacy, spec 14 section 0.3) and
// test_jsRuntimeRunsWithoutFileWritesOrChildProcesses (replaced by the Windows sandbox test in Native.Tests). The
// browser, runtime-argument and fallback tests are in BrowserSessionsTests and Native.Tests/RemoteMedia.
public sealed class YouTubeRemoteMediaSourceTests
{
    private static YouTubeRemoteMediaSource Source() => YouTubeUrls.Normalize("https://youtu.be/dQw4w9WgXcQ");

    [Fact]
    public void Normalize_accepts_watch_share_shorts_and_parameterized_urls()
    {
        string[] urls =
        [
            "https://www.youtube.com/watch?v=dQw4w9WgXcQ",
            "https://youtu.be/dQw4w9WgXcQ?t=42",
            "https://youtube.com/shorts/dQw4w9WgXcQ?feature=share",
            "https://m.youtube.com/watch?list=PL123&v=dQw4w9WgXcQ",
        ];

        var sources = urls.Select(YouTubeUrls.Normalize).ToList();

        Assert.Equal(["dQw4w9WgXcQ"], sources.Select(s => s.MediaId).Distinct());
        Assert.Equal(["https://www.youtube.com/watch?v=dQw4w9WgXcQ"], sources.Select(s => s.CanonicalUrl.AbsoluteUri).Distinct());
    }

    [Fact]
    public void Normalize_rejects_playlist_other_provider_and_malformed_video_id()
    {
        Assert.Equal(YouTubeUrlError.Playlist, Assert.Throws<YouTubeUrlException>(() => YouTubeUrls.Normalize("https://youtube.com/playlist?list=PL123")).Error);
        Assert.Equal(YouTubeUrlError.UnsupportedProvider, Assert.Throws<YouTubeUrlException>(() => YouTubeUrls.Normalize("https://vimeo.com/123456")).Error);
        Assert.Equal(YouTubeUrlError.MissingVideoId, Assert.Throws<YouTubeUrlException>(() => YouTubeUrls.Normalize("https://youtu.be/not-valid")).Error);
        Assert.Equal(YouTubeUrlError.MalformedUrl, Assert.Throws<YouTubeUrlException>(() => YouTubeUrls.Normalize("http://youtu.be/dQw4w9WgXcQ")).Error);
    }

    [Fact]
    public void Normalize_accepts_embed_live_music_and_empty_path_with_v()
    {
        foreach (var url in new[] { "https://www.youtube.com/embed/dQw4w9WgXcQ", "https://youtube.com/live/dQw4w9WgXcQ", "https://music.youtube.com/watch?v=dQw4w9WgXcQ", "https://www.youtube.com/?v=dQw4w9WgXcQ", "https://www.youtu.be/dQw4w9WgXcQ" })
        {
            Assert.Equal("dQw4w9WgXcQ", YouTubeUrls.Normalize(url).MediaId);
        }

        Assert.Equal(YouTubeUrlError.MissingVideoId, Assert.Throws<YouTubeUrlException>(() => YouTubeUrls.Normalize("https://www.youtube.com/channel/abc")).Error);
        Assert.Equal(RemoteMessageKeys.UrlPlaylist, new YouTubeUrlException(YouTubeUrlError.Playlist).MessageKey);
    }

    [Fact]
    public void NormalizeBatch_removes_repeated_canonical_video_ids()
    {
        var sources = YouTubeUrls.NormalizeBatch("https://youtu.be/dQw4w9WgXcQ\nhttps://youtube.com/watch?v=dQw4w9WgXcQ&t=10\nhttps://youtube.com/shorts/aqz-KE-bpKQ");

        Assert.Equal(["dQw4w9WgXcQ", "aqz-KE-bpKQ"], sources.Select(s => s.MediaId));
        Assert.Throws<YouTubeUrlException>(() => YouTubeUrls.NormalizeBatch("https://youtu.be/dQw4w9WgXcQ  nope"));
    }

    [Fact]
    public void ValidateBatch_reports_valid_duplicate_and_invalid_lines()
    {
        var validation = YouTubeUrls.ValidateBatch("https://youtu.be/dQw4w9WgXcQ\nhttps://youtube.com/watch?v=dQw4w9WgXcQ&t=10\nnot-a-youtube-url\nhttps://youtube.com/shorts/aqz-KE-bpKQ");

        Assert.Equal(["dQw4w9WgXcQ", "aqz-KE-bpKQ"], validation.Sources.Select(s => s.MediaId));
        Assert.Equal(1, validation.DuplicateCount);
        Assert.Equal(["not-a-youtube-url"], validation.InvalidValues);
    }

    [Fact]
    public void ValidateBatch_reports_urls_already_in_batch_as_duplicates()
    {
        var validation = YouTubeUrls.ValidateBatch("https://youtu.be/dQw4w9WgXcQ", new HashSet<string> { "dQw4w9WgXcQ" });

        Assert.Empty(validation.Sources);
        Assert.Equal(1, validation.DuplicateCount);
    }

    [Fact]
    public void Caption_selection_prefers_authored_original_language_then_automatic()
    {
        var authored = new RemoteCaptionTrack("uk", "Ukrainian", RemoteCaptionKind.Authored);
        var automatic = new RemoteCaptionTrack("uk-orig", "Ukrainian (auto-generated)", RemoteCaptionKind.Automatic);

        Assert.Equal(authored, RemoteCaptionSelection.Preferred([authored], [automatic], "uk"));
        Assert.Equal(automatic, RemoteCaptionSelection.Preferred([], [automatic], "uk"));
        Assert.Null(RemoteCaptionSelection.Preferred([new RemoteCaptionTrack("de", "German", RemoteCaptionKind.Authored)], [], "uk"));
        Assert.Null(RemoteCaptionSelection.Preferred([authored], [automatic], null));
    }

    [Fact]
    public void Extractor_failure_classification_distinguishes_private_video_from_expired_session()
    {
        Assert.Equal(RemoteMediaFailure.SourceUnavailable, YtDlpFailureClassifier.Classify("Private video"));
        Assert.Equal(RemoteMediaFailure.AuthorizationRequired, YtDlpFailureClassifier.Classify("Sign in to confirm"));
        Assert.Equal(RemoteMediaFailure.BotVerificationRequired, YtDlpFailureClassifier.Classify("Sign in to confirm you're not a bot"));
        Assert.Equal(RemoteMediaFailure.BrowserCookiesUnavailable, YtDlpFailureClassifier.Classify("ERROR: failed to load cookies"));
        Assert.Equal(RemoteMediaFailure.SourceUnavailable, YtDlpFailureClassifier.Classify("Private video. Sign in if you have access"));
    }

    [Fact]
    public void Classification_covers_every_section_7_7_rule()
    {
        Assert.Equal(RemoteMediaFailure.SourceUnavailable, YtDlpFailureClassifier.Classify("This video has been removed by the uploader"));
        Assert.Equal(RemoteMediaFailure.SourceUnavailable, YtDlpFailureClassifier.Classify("This video is not available in your country"));
        Assert.Equal(RemoteMediaFailure.BrowserCookiesUnavailable, YtDlpFailureClassifier.Classify("ERROR: Failed to decrypt with DPAPI. cookie"));
        Assert.Equal(RemoteMediaFailure.BrowserCookiesUnavailable, YtDlpFailureClassifier.Classify("could not find firefox cookies"));
        Assert.Equal(RemoteMediaFailure.BotVerificationRequired, YtDlpFailureClassifier.Classify("Please confirm you’re not a robot"));
        Assert.Equal(RemoteMediaFailure.AuthorizationRequired, YtDlpFailureClassifier.Classify("login required"));
        Assert.Equal(RemoteMediaFailure.ExtractorOutdated, YtDlpFailureClassifier.Classify("ERROR: Unsupported URL: https://x"));
        Assert.Equal(RemoteMediaFailure.ExtractorOutdated, YtDlpFailureClassifier.Classify("extractor error; please update yt-dlp"));
        Assert.Equal(RemoteMediaFailure.AcquisitionFailed, YtDlpFailureClassifier.Classify("HTTP Error 500"));
        Assert.True(YtDlpFailureClassifier.IsBrowserCookieDatabaseFailure("ERROR: Could not copy Chrome cookie database"));
        Assert.True(YtDlpFailureClassifier.IsBrowserCookieDatabaseFailure("cookies: database is locked"));
        Assert.False(YtDlpFailureClassifier.IsBrowserCookieDatabaseFailure("Private video"));
    }

    [Fact]
    public void Browser_recovery_is_needed_for_sign_in_cookies_and_bot_check()
    {
        var recovery = Enum.GetValues<RemoteMediaFailure>().Where(f => new RemoteMediaException(f).RequiresBrowserRecovery);
        Assert.Equal([RemoteMediaFailure.AuthorizationRequired, RemoteMediaFailure.BrowserCookiesUnavailable, RemoteMediaFailure.BotVerificationRequired], recovery);
        Assert.Equal("Remote_MalformedMetadata", RemoteMessageKeys.Failure(RemoteMediaFailure.SourceIdentityMismatch));
        Assert.Equal("Remote_UnsupportedDrm", RemoteMessageKeys.Failure(RemoteMediaFailure.UnsupportedDrm));
    }

    [Fact]
    public void Metadata_decoder_selects_compatible_audio_only_format_and_original_captions()
    {
        const string json = """
        {
          "id": "dQw4w9WgXcQ",
          "title": "A video",
          "uploader": "A channel",
          "description": "Source description",
          "duration": 125.5,
          "original_language": "uk",
          "is_live": false,
          "availability": "public",
          "formats": [
            {"format_id":"video","ext":"mp4","acodec":"none","vcodec":"avc1","tbr":900},
            {"format_id":"audio-low","ext":"m4a","acodec":"mp4a.40.2","vcodec":"none","abr":64},
            {"format_id":"audio-best","ext":"m4a","acodec":"mp4a.40.2","vcodec":"none","abr":128}
          ],
          "subtitles": {"uk":[{"name":"Ukrainian","ext":"vtt"}]},
          "automatic_captions": {"uk-orig":[{"name":"Ukrainian (auto-generated)","ext":"vtt"}]}
        }
        """;

        var metadata = RemoteMediaMetadataDecoder.DecodeYtDlpJson(Encoding.UTF8.GetBytes(json), Source());

        Assert.Equal("A video", metadata.Source.Title);
        Assert.Equal("A channel", metadata.Source.ChannelName);
        Assert.Equal("Source description", metadata.Source.Description);
        Assert.Equal("https://www.youtube.com/watch?v=dQw4w9WgXcQ", metadata.Source.CanonicalUrl);
        Assert.Equal("audio-best", metadata.AudioFormatId);
        Assert.Equal(RemoteCaptionKind.Authored, metadata.PreferredCaption?.Kind);
        Assert.Equal(125.5, metadata.DurationSeconds, 3);
    }

    [Fact]
    public void Metadata_decoder_rejects_live_and_missing_audio_only_formats()
    {
        const string live = """{"id":"dQw4w9WgXcQ","title":"Live","duration":1,"is_live":true,"formats":[]}""";
        const string videoOnly = """{"id":"dQw4w9WgXcQ","title":"Video","duration":1,"is_live":false,"formats":[{"format_id":"video","ext":"mp4","acodec":"none","vcodec":"avc1"}]}""";

        Assert.Equal(RemoteMediaFailure.UnsupportedLiveStream, Decode(live));
        Assert.Equal(RemoteMediaFailure.NoAudioOnlyStream, Decode(videoOnly));
    }

    [Fact]
    public void Metadata_decoder_rejects_identity_drm_duration_and_bad_json()
    {
        const string audio = """[{"format_id":"a","ext":"m4a","acodec":"mp4a","vcodec":"none","filesize_approx":1234}]""";
        Assert.Equal(RemoteMediaFailure.SourceIdentityMismatch, Decode("""{"id":"aqz-KE-bpKQ","title":"x","duration":1,"formats":""" + audio + "}"));
        Assert.Equal(RemoteMediaFailure.UnsupportedDrm, Decode("""{"id":"dQw4w9WgXcQ","title":"x","duration":1,"availability":"premium_only","formats":""" + audio + "}"));
        Assert.Equal(RemoteMediaFailure.UnsupportedDrm, Decode("""{"id":"dQw4w9WgXcQ","title":"x","duration":1,"formats":[{"format_id":"a","ext":"m4a","acodec":"mp4a","has_drm":true}]}"""));
        Assert.Equal(RemoteMediaFailure.MalformedMetadata, Decode("""{"id":"dQw4w9WgXcQ","title":"x","duration":0,"formats":""" + audio + "}"));
        Assert.Equal(RemoteMediaFailure.MalformedMetadata, Decode("""{"id":"dQw4w9WgXcQ","formats":[]}"""));
        Assert.Equal(RemoteMediaFailure.MalformedMetadata, Decode("not json"));

        var metadata = RemoteMediaMetadataDecoder.DecodeYtDlpJson(Encoding.UTF8.GetBytes("""{"id":"dQw4w9WgXcQ","title":"x","duration":1,"formats":""" + audio + "}"), Source());
        Assert.Equal(1234, metadata.EstimatedAudioBytes);
        Assert.Null(metadata.PreferredCaption);
    }

    [Fact]
    public void Metadata_decoder_skips_live_chat_and_prefers_the_vtt_entry()
    {
        const string json = """
        {"id":"dQw4w9WgXcQ","title":"x","duration":3,"original_language":"en",
         "formats":[{"format_id":"a","ext":"mp3","acodec":"mp3","vcodec":null,"tbr":10}],
         "subtitles":{"live_chat":[{"ext":"json"}],"en-US":[{"name":"English (US) srv","ext":"srv3"},{"name":"English (US)","ext":"vtt"}]}}
        """;

        var caption = RemoteMediaMetadataDecoder.DecodeYtDlpJson(Encoding.UTF8.GetBytes(json), Source()).PreferredCaption;

        Assert.Equal(new RemoteCaptionTrack("en-US", "English (US)", RemoteCaptionKind.Authored), caption);
    }

    [Fact]
    public void WebVtt_parser_removes_timing_markup_and_repeated_caption_frames()
    {
        const string vtt = "WEBVTT\n\n00:00:00.000 --> 00:00:01.000\n<c>Привіт</c>\n\n00:00:01.000 --> 00:00:02.000\n<c>Привіт</c>\n\n00:00:02.000 --> 00:00:03.000\nсвіте";

        Assert.Equal("Привіт\nсвіте", WebVttTranscriptParser.Parse(vtt));
    }

    [Fact]
    public void WebVtt_parser_drops_cue_numbers_notes_styles_and_decodes_entities()
    {
        const string vtt = "WEBVTT\r\n\r\nNOTE made by hand\r\n\r\nSTYLE\r\n\r\n1\r\n00:00.000 --> 00:01.000\r\nTom &amp; Jerry &lt;3 &gt;\r\n2\r\n00:01.000 --> 00:02.000\r\n<00:00:01.500><c> </c>";

        Assert.Equal("Tom & Jerry <3 >", WebVttTranscriptParser.Parse(vtt));
    }

    [Fact]
    public void Runtime_arguments_use_selected_browser_session_quickjs_and_exact_audio_format()
    {
        var session = new BrowserSession(BrowserKind.Edge, "Profile 2", "Work");
        const string qjs = @"C:\Users\me\AppData\Local\Diduny\tools\remote-media\v-qjs-1\qjs.exe";

        var metadata = YtDlpArguments.Metadata(Source(), session, qjs);
        var download = YtDlpArguments.Download(Source(), session, qjs, "audio-best", @"C:\Temp\source.%(ext)s");

        Assert.Contains("edge:Profile 2", metadata);
        Assert.Contains("quickjs:" + qjs, metadata);
        Assert.Contains("--dump-single-json", metadata);
        Assert.Contains("audio-best", download);
        Assert.Contains("--no-playlist", download);
        Assert.DoesNotContain(download, a => a.Contains("bestvideo", StringComparison.Ordinal));
        Assert.Equal("https://www.youtube.com/watch?v=dQw4w9WgXcQ", download[^1]);
    }

    [Fact]
    public void No_browser_runs_without_cookies_and_public_fallback_removes_them()
    {
        var withoutSession = YtDlpArguments.Metadata(Source(), null, "qjs.exe");
        Assert.DoesNotContain("--cookies-from-browser", withoutSession);
        Assert.Null(YtDlpArguments.RemovingBrowserSession(withoutSession));

        var withSession = YtDlpArguments.Caption(Source(), new RemoteCaptionTrack("en", "English", RemoteCaptionKind.Automatic), new BrowserSession(BrowserKind.Firefox, null, null), "qjs.exe", "caption.%(ext)s");
        Assert.Contains("--write-auto-subs", withSession);
        Assert.Contains("firefox", withSession);
        var fallback = YtDlpArguments.RemovingBrowserSession(withSession)!;
        Assert.DoesNotContain("--cookies-from-browser", fallback);
        Assert.DoesNotContain("firefox", fallback);
        Assert.Equal(withSession.Count - 2, fallback.Count);
    }

    [Fact]
    public void Progress_lines_give_bytes_and_total_or_estimate()
    {
        var progress = YtDlpArguments.ParseProgress("[info] x\ndiduny-progress:100:1000:NA\r\ndiduny-progress:200:NA:2000\ndiduny-progress:300:NA:NA\ndiduny-progress:x:1:1").ToList();

        Assert.Equal([new RemoteDownloadProgress(100, 1000), new RemoteDownloadProgress(200, 2000), new RemoteDownloadProgress(300, null)], progress);
        Assert.True(YtDlpArguments.IsAudioOutput("source.m4a"));
        Assert.False(YtDlpArguments.IsAudioOutput("source.m4a.part"));
        Assert.False(YtDlpArguments.IsAudioOutput("caption.en.vtt"));
    }

    [Fact]
    public void Remote_duplicate_matcher_prefers_provider_identity_and_supports_legacy_title_duration_fallback()
    {
        var source = new RemoteMediaSourceMetadata
        {
            Provider = YouTubeRemoteMediaSource.Provider,
            MediaId = "dQw4w9WgXcQ",
            CanonicalUrl = "https://www.youtube.com/watch?v=dQw4w9WgXcQ",
            Title = "A Useful Video",
            ChannelName = "Channel",
        };
        var exact = MakeRemoteRecording("different.mov", 10, source);
        var legacy = MakeRemoteRecording("A Useful Video.mp4", 121.4, null);

        Assert.True(RemoteRecordingDuplicateMatcher.Matches(exact, source, 999));
        Assert.True(RemoteRecordingDuplicateMatcher.Matches(legacy, source, 120));
        Assert.False(RemoteRecordingDuplicateMatcher.Matches(legacy, source, 124));

        legacy = legacy with
        {
            Status = ProcessingStatus.Failed,
            TranscriptionText = null,
            SourceCaptionArtifacts = [new TranscriptArtifact { Text = "Reusable captions", LanguageCode = "en", Provenance = TranscriptArtifact.ArtifactProvenance.YoutubeAuthored }],
        };
        Assert.True(RemoteRecordingDuplicateMatcher.Matches(legacy, source, 120));
        Assert.Equal("a useful video", RemoteRecordingDuplicateMatcher.NormalizedTitle("  Á   USEFUL vídeo.mp4"));
    }

    private static RemoteMediaFailure Decode(string json) =>
        Assert.Throws<RemoteMediaException>(() => RemoteMediaMetadataDecoder.DecodeYtDlpJson(Encoding.UTF8.GetBytes(json), Source())).Failure;

    private static Recording MakeRemoteRecording(string sourceFileName, double duration, RemoteMediaSourceMetadata? remoteSource) => new()
    {
        Id = Guid.NewGuid(),
        CreatedAt = DateTimeOffset.UtcNow,
        Type = RecordingType.FileTranscription,
        AudioFileName = "audio.m4a",
        DurationSeconds = duration,
        FileSizeBytes = 10,
        Status = ProcessingStatus.Translated,
        TranscriptionText = "Existing",
        SourceFileName = sourceFileName,
        RemoteSource = remoteSource,
    };
}
