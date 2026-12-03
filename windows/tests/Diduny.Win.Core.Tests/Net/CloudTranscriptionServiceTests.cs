using System.Text;
using System.Text.Json.Nodes;
using Diduny.Win.Core.Net;
using Diduny.Win.Core.Session;
using Diduny.Win.Core.Tests.TestSupport;

namespace Diduny.Win.Core.Tests.Net;

// Port of: CloudTranscriptionConfigTests (DidunyTests/CloudTranscriptionConfigTests.swift), run against
// CloudTranscriptionService.makeTranscriptionConfig (RecordingQueueService.buildCloudTranscriptionConfig builds the same keys).
// Skipped: CloudTranscriptionServiceE2ETests (live proxy).
// Added: the request fixtures transcriptions.request.config*.json, the response fixtures, multipart parts, 401/402 rules.
public sealed class CloudTranscriptionServiceTests
{
    private static readonly byte[] Flac = [.. "fLaC"u8, 0, 0, 0, 34, 1, 2, 3, 4, 5, 6, 7, 8];

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public void T5_LA_23_no_languages_sends_no_hint_and_no_strict_flag()
    {
        var config = CloudTranscriptionService.MakeTranscriptionConfig(new CloudLanguageConfig([], false));

        Assert.False(config.ContainsKey("language_hints"));
        Assert.False(config.ContainsKey("language_hints_strict"));
    }

    [Fact]
    public void Languages_set_send_strict_hints()
    {
        var config = CloudTranscriptionService.MakeTranscriptionConfig(new CloudLanguageConfig(["en", "uk"], false), enableSpeakerDiarization: true);

        SharedFiles.AssertJsonEqual(
            JsonNode.Parse("""{"mode":"transcribe","enable_speaker_diarization":true,"language_hints":["en","uk"],"language_hints_strict":true}""")!,
            config);
    }

    [Fact]
    public void Resolve_language_config_prefers_forced_then_explicit_then_settings()
    {
        Assert.Equal(["uk"], CloudTranscriptionService.ResolveLanguageConfig(["en"], " de ", [" uk ", " "]).Hints);
        Assert.False(CloudTranscriptionService.ResolveLanguageConfig(["en"], forcedLanguageHints: []).Strict);
        Assert.Equal(["de"], CloudTranscriptionService.ResolveLanguageConfig(["en"], " de ").Hints);
        var settings = CloudTranscriptionService.ResolveLanguageConfig(["en"], "  ");
        Assert.Equal(["en"], settings.Hints);
        Assert.True(settings.Strict);
        Assert.False(CloudTranscriptionService.ResolveLanguageConfig([]).Strict);
    }

    [Fact]
    public void Dictation_config_equals_the_fixture()
    {
        var config = CloudTranscriptionService.MakeTranscriptionConfig(
            new CloudLanguageConfig(["uk", "en"], true),
            fillerWords: ["е-е", "ем", "uh", "um"]);
        new SpeechUserContext { Domain = "software development", Terms = ["Diduny", "Velopack", "WinUI"] }.Apply(config);

        SharedFiles.AssertJsonEqual(SharedFiles.ApiFixture("transcriptions.request.config.json"), config);
    }

    [Fact]
    public void Meeting_config_equals_the_fixture()
    {
        var config = CloudTranscriptionService.MakeTranscriptionConfig(new CloudLanguageConfig(["uk", "en"], true), enableSpeakerDiarization: true);
        new SpeechUserContext { Text = "Meeting: Weekly sync", Terms = ["Taras Example", "Iryna Example"] }.Apply(config);

        SharedFiles.AssertJsonEqual(SharedFiles.ApiFixture("transcriptions.request.config.meeting.json"), config);
    }

    [Fact]
    public void One_way_translation_config_equals_the_fixture()
    {
        // The hints are the user hints plus the target.
        var config = CloudTranscriptionService.MakeOneWayTranslationConfig("en", new CloudLanguageConfig(["uk"], true));

        SharedFiles.AssertJsonEqual(SharedFiles.ApiFixture("transcriptions.request.config.translate-one-way.json"), config);

        var noHints = CloudTranscriptionService.MakeOneWayTranslationConfig("en", new CloudLanguageConfig([], false));
        Assert.False(noHints.ContainsKey("language_hints"));
    }

    [Fact]
    public void Two_way_translation_config_equals_the_fixture()
    {
        var config = CloudTranscriptionService.MakeTwoWayTranslationConfig("en", "uk", new CloudLanguageConfig(["en", "uk"], true));
        new SpeechUserContext
        {
            Terms = ["Diduny"],
            TranslationTerms = [new SpeechTranslationTerm("застосунок", "app")],
        }.Apply(config);

        SharedFiles.AssertJsonEqual(SharedFiles.ApiFixture("transcriptions.request.config.translate-two-way.json"), config);
    }

    [Fact]
    public async Task Upload_is_multipart_with_an_audio_and_a_config_part()
    {
        var proxy = new FakeProxy(_ => Fixture("transcriptions.response.json"), FakeProxy.SignedIn());
        var service = new CloudTranscriptionService(proxy.Auth, proxy.Transport);

        var text = await service.TranscribeAsync(
            Flac,
            new CloudLanguageConfig(["uk", "en"], true),
            ["е-е", "ем", "uh", "um"],
            new SpeechUserContext { Domain = "software development", Terms = ["Diduny", "Velopack", "WinUI"] },
            Ct);

        Assert.Equal("Привіт, це тестовий запис.", text);
        var request = Assert.Single(proxy.Handler.Requests);
        Assert.Equal(HttpMethod.Post, request.Method);
        Assert.Equal("/api/v1/transcriptions", request.Path);
        Assert.Equal("Bearer access", request.Authorization);
        var boundary = request.ContentType!.Split("boundary=")[1];
        Assert.StartsWith("multipart/form-data; boundary=", request.ContentType, StringComparison.Ordinal);

        var parts = ParseMultipart(request.Body, boundary);
        Assert.Equal(2, parts.Count);
        Assert.Contains("Content-Disposition: form-data; name=\"audio\"; filename=\"recording.flac\"", parts[0].Headers, StringComparison.Ordinal);
        Assert.Contains("Content-Type: audio/flac", parts[0].Headers, StringComparison.Ordinal);
        Assert.Equal(Flac, parts[0].Body);
        Assert.Contains("Content-Disposition: form-data; name=\"config\"", parts[1].Headers, StringComparison.Ordinal);
        Assert.Contains("Content-Type: text/plain", parts[1].Headers, StringComparison.Ordinal);
        SharedFiles.AssertJsonEqual(SharedFiles.ApiFixture("transcriptions.request.config.json"), JsonNode.Parse(parts[1].Body));
    }

    [Fact]
    public async Task A_402_surfaces_the_used_and_limit_hours_without_a_retry()
    {
        var proxy = new FakeProxy(_ => Fixture("transcriptions.402.response.json", 402), FakeProxy.SignedIn());
        var service = new CloudTranscriptionService(proxy.Auth, proxy.Transport);
        var reached = 0;
        service.UsageLimitReached += (_, _) => reached++;

        var error = await Assert.ThrowsAsync<UsageLimitExceededException>(
            () => service.TranscribeAsync(Flac, new CloudLanguageConfig([], false), cancellationToken: Ct));

        Assert.Equal(2.0, error.UsedHours);
        Assert.Equal(2.0, error.LimitHours);
        Assert.Equal(TranscriptionError.UsageLimitExceeded, error.Error);
        Assert.Equal(1, reached);
        Assert.Single(proxy.Handler.Requests);

        proxy.Handler.Handler = (_, _) => Task.FromResult(FakeProxyHandler.Json("""{"error":"quota"}""", 402));
        var bare = await Assert.ThrowsAsync<UsageLimitExceededException>(
            () => service.TranscribeAsync(Flac, new CloudLanguageConfig([], false), cancellationToken: Ct));
        Assert.Equal(0, bare.UsedHours);
        Assert.Equal(0, bare.LimitHours);
    }

    [Fact]
    public async Task A_401_refreshes_and_sends_the_same_upload_once_more()
    {
        var proxy = new FakeProxy(
            r => r.Path switch
            {
                "/api/v1/auth/refresh" => FakeProxyHandler.Json("""{"accessToken":"new-access","accessTokenExpiresAt":2000000,"refreshToken":"new-refresh"}"""),
                _ when r.Authorization == "Bearer access" => FakeProxyHandler.Status(401),
                _ => Fixture("transcriptions.response.json"),
            },
            FakeProxy.SignedIn());
        var service = new CloudTranscriptionService(proxy.Auth, proxy.Transport);

        await service.TranscribeAsync(Flac, new CloudLanguageConfig([], false), cancellationToken: Ct);

        var requests = proxy.Handler.Requests.ToList();
        Assert.Equal(["/api/v1/transcriptions", "/api/v1/auth/refresh", "/api/v1/transcriptions"], requests.Select(r => r.Path));
        Assert.Equal(requests[0].Body, requests[2].Body);
        Assert.Equal("Bearer new-access", requests[2].Authorization);
    }

    [Fact]
    public async Task An_empty_text_is_an_empty_transcription_error_and_other_statuses_an_api_error()
    {
        var proxy = new FakeProxy(_ => FakeProxyHandler.Json("""{"text":"  \n","tokens":[]}"""), FakeProxy.SignedIn());
        var service = new CloudTranscriptionService(proxy.Auth, proxy.Transport);

        var empty = await Assert.ThrowsAsync<TranscriptionException>(
            () => service.TranscribeMeetingAsync(Flac, new CloudLanguageConfig([], false), cancellationToken: Ct));
        Assert.Equal(TranscriptionError.EmptyTranscription, empty.Error);

        proxy.Handler.Handler = (_, _) => Task.FromResult(FakeProxyHandler.Json("""{"error":"boom"}""", 500));
        var api = await Assert.ThrowsAsync<TranscriptionException>(
            () => service.TranslateOneWayAsync(Flac, "en", new CloudLanguageConfig([], false), cancellationToken: Ct));
        Assert.Equal(TranscriptionError.ApiError, api.Error);
        Assert.Equal(500, api.StatusCode);
    }

    [Fact]
    public void Bodies_above_10_MB_get_20_minutes()
    {
        Assert.Equal(TimeSpan.FromMinutes(20), CloudTranscriptionService.TimeoutFor((10 * 1024 * 1024) + 1));
        Assert.NotEqual(TimeSpan.FromMinutes(20), CloudTranscriptionService.TimeoutFor(10 * 1024 * 1024));
    }

    [Fact]
    public void Response_fixture_decodes()
    {
        var response = ProxyJson.Decode<TranscriptionResponse>(SharedFiles.ApiFixtureBytes("transcriptions.response.json"));

        Assert.NotNull(response);
        Assert.Equal("Привіт, це тестовий запис.", response.Text);
        Assert.Equal(4, response.Tokens.Count);
        Assert.Equal(120, response.Tokens[0].StartMs);
        Assert.Equal(540, response.Tokens[0].EndMs);
        Assert.Equal(0.97, response.Tokens[0].Confidence);
        Assert.Equal("uk", response.Tokens[0].Language);
        Assert.Null(response.Tokens[0].Speaker);

        var limit = ProxyJson.Decode<UsageLimitErrorResponse>(SharedFiles.ApiFixtureBytes("transcriptions.402.response.json"));
        Assert.Equal(2.0, limit?.UsedHours);
        Assert.Equal(2.0, limit?.LimitHours);
    }

    [Fact]
    public void Audio_format_comes_from_the_header_bytes()
    {
        Assert.Equal(("recording.flac", "audio/flac"), CloudTranscriptionService.DetectAudioFormat(Flac));
        Assert.Equal(("recording.wav", "audio/wav"), CloudTranscriptionService.DetectAudioFormat("RIFF\0\0\0\0WAVEfmt "u8));
        Assert.Equal(("recording.m4a", "audio/mp4"), CloudTranscriptionService.DetectAudioFormat("\0\0\0 ftypM4A "u8));
        Assert.Equal(("recording.mp3", "audio/mpeg"), CloudTranscriptionService.DetectAudioFormat("ID3\u0004\0\0\0\0\0\0\0\0"u8));
        Assert.Equal(("recording.ogg", "audio/ogg"), CloudTranscriptionService.DetectAudioFormat("OggS\0\0\0\0\0\0\0\0"u8));
        Assert.Equal(("recording.wav", "audio/wav"), CloudTranscriptionService.DetectAudioFormat("short"u8));
    }

    [Fact]
    public void Language_codes_normalize_like_the_Mac()
    {
        Assert.Equal("uk", SupportedLanguage.NormalizedCode(" UA "));
        Assert.Equal("pt", SupportedLanguage.NormalizedCode("pt_BR"));
        Assert.Equal("zh", SupportedLanguage.NormalizedCode("yue"));
        Assert.Null(SupportedLanguage.NormalizedCode("auto"));
        Assert.Equal("auto", SupportedLanguage.NormalizedCode("auto", allowAuto: true));
        Assert.Null(SupportedLanguage.NormalizedCode("mt"));
        Assert.Equal(["uk", "en"], SupportedLanguage.NormalizedCodes(["uk-UA", "ua", "EN"]));
        Assert.Equal(["uk", "en"], SupportedLanguage.NormalizedCodes(["xx"]));
        Assert.Equal(60, SupportedLanguage.CloudLanguageCodes.Count);
    }

    private static HttpResponseMessage Fixture(string name, int status = 200) =>
        FakeProxyHandler.Json(Encoding.UTF8.GetString(SharedFiles.ApiFixtureBytes(name)), status);

    private static List<(string Headers, byte[] Body)> ParseMultipart(byte[] body, string boundary)
    {
        // Latin-1 keeps one char per byte, so indexes in the text are indexes in the bytes.
        var text = Encoding.Latin1.GetString(body);
        Assert.EndsWith($"\r\n--{boundary}--\r\n", text, StringComparison.Ordinal);
        var parts = new List<(string, byte[])>();
        var sections = text.Split($"--{boundary}");
        var offset = 0;
        foreach (var section in sections)
        {
            var start = offset;
            offset += section.Length + boundary.Length + 2;
            if (!section.StartsWith("\r\n", StringComparison.Ordinal) || section.Length <= 2)
            {
                continue;
            }

            var headerEnd = section.IndexOf("\r\n\r\n", StringComparison.Ordinal);
            var headers = section[2..headerEnd];
            var bodyStart = start + headerEnd + 4;
            var bodyLength = section.Length - headerEnd - 4 - 2;
            parts.Add((headers, body.AsSpan(bodyStart, bodyLength).ToArray()));
        }

        return parts;
    }
}
