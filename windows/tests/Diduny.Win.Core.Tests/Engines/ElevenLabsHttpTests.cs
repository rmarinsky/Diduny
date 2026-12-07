using System.Net;
using System.Text;
using Diduny.Win.Core.Engines;
using Diduny.Win.Core.Engines.ElevenLabs;

namespace Diduny.Win.Core.Tests.Engines;

/// <summary>Answers queued (status, body) pairs, or throws; records each request with its body.</summary>
internal sealed class StubHttp : HttpMessageHandler
{
    public Queue<(int Status, string Body)> Responses { get; } = new();

    public Exception? FailWith { get; set; }

    public List<(HttpRequestMessage Request, string Body)> Requests { get; } = [];

    public HttpClient Client() => new(this);

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var body = request.Content is null ? string.Empty : await request.Content.ReadAsStringAsync(cancellationToken);
        Requests.Add((request, body));
        if (FailWith is not null)
        {
            throw FailWith;
        }

        var (status, text) = Responses.Dequeue();
        return new HttpResponseMessage((HttpStatusCode)status) { Content = new StringContent(text, Encoding.UTF8, "application/json") };
    }
}

// Port of: ElevenLabsBatchServiceTests, ElevenLabsErrorMappingTests, ElevenLabsAccountServiceTests
// (DidunyTests/ElevenLabsBatchServiceTests.swift). Not ported: testDiarizedMappingLabelsSpeakers (speaker words are P6,
// the parser keeps the text only), testMessagesHaveNoKeyAndAreNonEmpty (messages are resw strings on Windows; the
// exception carries no key, checked below), ElevenLabsCapabilitiesTests (no capability registry on Windows yet).
public sealed class ElevenLabsHttpTests : IDisposable
{
    private const string Sentinel = "sk_TEST_SENTINEL_0123456789";

    private const string HelloWorld = """
        {"language_code":"eng","language_probability":0.98,"text":"Hello world!","transcription_id":"tr_1",
         "words":[{"text":"Hello","type":"word","start":0,"end":0.5,"speaker_id":"speaker_0","logprob":-0.1},
                  {"text":" ","type":"spacing","start":0.5,"end":0.5,"speaker_id":"speaker_0"},
                  {"text":"(laughs)","type":"audio_event","start":0.5,"end":0.7,"speaker_id":"speaker_0"},
                  {"text":"world!","type":"word","start":null,"end":null,"speaker_id":null}]}
        """;

    private readonly StubHttp stub = new();
    private readonly string audio = Path.Combine(Path.GetTempPath(), $"el-{Guid.NewGuid():N}.wav");
    private int sleeps;

    public ElevenLabsHttpTests() => File.WriteAllBytes(audio, [1, 2, 3, 4]);

    public void Dispose() => File.Delete(audio);

    private ElevenLabsBatchService Service() => new(stub.Client(), () => Sentinel, _ =>
    {
        sleeps += 1;
        return Task.CompletedTask;
    });

    private async Task AssertThrows(ElevenLabsErrorKind expected)
    {
        var error = await Assert.ThrowsAsync<ElevenLabsException>(() => Service().TranscribeAsync(audio, cancellationToken: TestContext.Current.CancellationToken));
        Assert.Equal(expected, error.Kind);
        Assert.DoesNotContain(Sentinel, error.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Request_shape()
    {
        stub.Responses.Enqueue((200, HelloWorld));
        await Service().TranscribeAsync(audio, "uk", diarize: true, TestContext.Current.CancellationToken);
        var (request, body) = stub.Requests[0];
        Assert.Equal(HttpMethod.Post, request.Method);
        Assert.Equal("https://api.elevenlabs.io/v1/speech-to-text", request.RequestUri!.AbsoluteUri);
        Assert.Equal(Sentinel, request.Headers.GetValues("xi-api-key").Single());
        Assert.StartsWith("multipart/form-data; boundary=", request.Content!.Headers.ContentType!.ToString(), StringComparison.Ordinal);
        Assert.Contains("name=model_id\r\n\r\nscribe_v2\r\n", body, StringComparison.Ordinal);
        Assert.Contains("name=language_code\r\n\r\nuk\r\n", body, StringComparison.Ordinal);
        Assert.Contains("name=diarize\r\n\r\ntrue\r\n", body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Multipart_body_fields()
    {
        using var content = ElevenLabsBatchService.MultipartBody([("model_id", "scribe_v2"), ("language_code", "uk")], audio, "B");
        var body = await content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        Assert.Contains("name=model_id\r\n\r\nscribe_v2\r\n", body, StringComparison.Ordinal);
        Assert.Contains("name=language_code\r\n\r\nuk\r\n", body, StringComparison.Ordinal);
        Assert.Contains("name=file; filename=", body, StringComparison.Ordinal);
        Assert.EndsWith("--B--\r\n", body, StringComparison.Ordinal);
        Assert.DoesNotContain("enable_logging", body, StringComparison.Ordinal);
    }

    [Fact]
    public void Response_mapping()
    {
        var result = ElevenLabsBatchService.Parse(Encoding.UTF8.GetBytes(HelloWorld));
        Assert.Equal("Hello world!", result.Text);
        Assert.Equal("tr_1", result.TranscriptionId);
        Assert.Equal("en", result.LanguageCode);
    }

    [Fact]
    public void Multichannel_empty_and_malformed()
    {
        var multi = """{"transcripts":[{"language_code":"en","text":"a","words":[]},{"text":"b","words":[]}],"transcription_id":"t"}""";
        Assert.Equal("a\nb", ElevenLabsBatchService.Parse(Encoding.UTF8.GetBytes(multi)).Text);
        Assert.Equal(string.Empty, ElevenLabsBatchService.Parse("""{"language_code":"en","text":"","words":[]}"""u8).Text);
        Assert.Equal(ElevenLabsErrorKind.InvalidResponse, Assert.Throws<ElevenLabsException>(() => ElevenLabsBatchService.Parse("not json"u8)).Kind);
    }

    [Fact]
    public async Task Retries_once_on_429_then_succeeds()
    {
        stub.Responses.Enqueue((429, "{}"));
        stub.Responses.Enqueue((200, HelloWorld));
        var result = await Service().TranscribeAsync(audio, cancellationToken: TestContext.Current.CancellationToken);
        Assert.Equal("tr_1", result.TranscriptionId);
        Assert.Equal(2, stub.Requests.Count);
        Assert.Equal(1, sleeps);
    }

    [Fact]
    public async Task Two_429s_give_rate_limited_after_two_requests()
    {
        stub.Responses.Enqueue((429, "{}"));
        stub.Responses.Enqueue((429, "{}"));
        await AssertThrows(ElevenLabsErrorKind.RateLimited);
        Assert.Equal(2, stub.Requests.Count);
    }

    [Theory]
    [InlineData(401, ElevenLabsErrorKind.InvalidKey)]
    [InlineData(402, ElevenLabsErrorKind.QuotaExceeded)]
    [InlineData(403, ElevenLabsErrorKind.MissingPermission)]
    public async Task Auth_and_quota_are_not_retried(int status, ElevenLabsErrorKind expected)
    {
        stub.Responses.Enqueue((status, "{}"));
        await AssertThrows(expected);
        Assert.Single(stub.Requests);
    }

    [Fact]
    public async Task Network_failure_maps_to_network()
    {
        stub.FailWith = new HttpRequestException("offline");
        await AssertThrows(ElevenLabsErrorKind.Network);
    }

    [Fact]
    public async Task Delete_request_shape_and_mapping()
    {
        var deleter = new ElevenLabsTranscriptDeleter(stub.Client());
        foreach (var status in new[] { 200, 404, 401, 403, 500, 429 })
        {
            stub.Responses.Enqueue((status, "{}"));
        }

        var results = new List<RemoteDeleteResult>();
        for (var i = 0; i < 6; i++)
        {
            results.Add(await deleter.DeleteTranscriptAsync("tr_1", Sentinel));
        }

        Assert.Equal([RemoteDeleteResult.Deleted, RemoteDeleteResult.NotFound, RemoteDeleteResult.Unauthorized, RemoteDeleteResult.Unauthorized, RemoteDeleteResult.RetryLater, RemoteDeleteResult.RetryLater], results);
        var request = stub.Requests[0].Request;
        Assert.Equal(HttpMethod.Delete, request.Method);
        Assert.Equal("https://api.elevenlabs.io/v1/speech-to-text/transcripts/tr_1", request.RequestUri!.AbsoluteUri);
        Assert.Equal(Sentinel, request.Headers.GetValues("xi-api-key").Single());
    }

    [Theory]
    [InlineData(401, """{"detail":{"type":"authentication_error","code":"invalid_api_key","message":"x"}}""", ElevenLabsErrorKind.InvalidKey)]
    [InlineData(401, """{"detail":{"status":"invalid_api_key","message":"x"}}""", ElevenLabsErrorKind.InvalidKey)]
    [InlineData(400, """{"detail":{"status":"quota_exceeded","message":"x"}}""", ElevenLabsErrorKind.QuotaExceeded)]
    [InlineData(402, """{"detail":{"code":"insufficient_credits"}}""", ElevenLabsErrorKind.QuotaExceeded)]
    [InlineData(403, """{"detail":{"code":"insufficient_permissions"}}""", ElevenLabsErrorKind.MissingPermission)]
    [InlineData(403, """{"detail":{"code":"model_access_denied"}}""", ElevenLabsErrorKind.PlanOrModelNotAvailable)]
    [InlineData(429, """{"detail":{"code":"concurrent_limit_exceeded"}}""", ElevenLabsErrorKind.RateLimited)]
    [InlineData(422, """{"detail":[{"loc":["body"],"msg":"m","type":"value_error"}]}""", ElevenLabsErrorKind.Unknown)]
    [InlineData(403, """{"detail":{"status":"unaccepted_terms","message":"Accept the terms"}}""", ElevenLabsErrorKind.TermsNotAccepted)]
    [InlineData(401, """{"detail":{"status":"detected_unusual_activity","message":"Unusual activity detected. Free Tier usage disabled."}}""", ElevenLabsErrorKind.UnusualActivity)]
    public void Error_shapes(int status, string body, ElevenLabsErrorKind expected) =>
        Assert.Equal(expected, ElevenLabsException.FromHttp(status, Encoding.UTF8.GetBytes(body)).Kind);

    [Fact]
    public void Unknown_keeps_the_request_id()
    {
        var error = ElevenLabsException.FromHttp(500, """{"detail":{"code":"internal_error","request_id":"req_9"}}"""u8);
        Assert.Equal(ElevenLabsErrorKind.Unknown, error.Kind);
        Assert.Equal("req_9", error.Detail);
        Assert.Equal(500, error.Status);
    }

    // MARK: Account

    private const string Subscription = """{"tier":"starter","character_count":1000,"character_limit":10000,"next_character_count_reset_unix":1700000000,"status":"active"}""";

    [Fact]
    public async Task Test_connection_ok_with_plan_and_usage()
    {
        stub.Responses.Enqueue((200, Subscription));
        stub.Responses.Enqueue((200, Subscription));
        var service = new ElevenLabsAccountService(stub.Client());
        var health = await service.TestConnectionAsync(Sentinel, TestContext.Current.CancellationToken);
        Assert.Equal(ProviderHealth.Healthy("starter"), health);
        var request = stub.Requests[0].Request;
        Assert.Equal("https://api.elevenlabs.io/v1/user/subscription", request.RequestUri!.AbsoluteUri);
        Assert.Equal(HttpMethod.Get, request.Method);
        Assert.Equal(Sentinel, request.Headers.GetValues("xi-api-key").Single());
        var usage = await service.FetchUsageAsync(Sentinel, TestContext.Current.CancellationToken);
        Assert.Equal(new ProviderUsage("starter", 1000, 10000, DateTimeOffset.FromUnixTimeSeconds(1_700_000_000)), usage);
    }

    [Fact]
    public async Task Test_connection_failures()
    {
        var service = new ElevenLabsAccountService(stub.Client());
        stub.Responses.Enqueue((401, "{}"));
        Assert.Equal(ElevenLabsErrorKind.InvalidKey, (await service.TestConnectionAsync(Sentinel, TestContext.Current.CancellationToken)).Failure!.Kind);
        stub.FailWith = new HttpRequestException("timeout");
        Assert.Equal(ElevenLabsErrorKind.Network, (await service.TestConnectionAsync(Sentinel, TestContext.Current.CancellationToken)).Failure!.Kind);
    }

    [Fact]
    public async Task Restricted_key_without_user_read_still_works()
    {
        const string body = """{"detail":{"status":"missing_permissions","message":"The API key you used is missing the permission user_read to execute this operation."}}""";
        stub.Responses.Enqueue((401, body));
        var health = await new ElevenLabsAccountService(stub.Client()).TestConnectionAsync(Sentinel, TestContext.Current.CancellationToken);
        Assert.Equal(ProviderHealth.Healthy(string.Empty), health);
        Assert.Equal(ElevenLabsErrorKind.MissingPermission, ElevenLabsException.FromHttp(401, Encoding.UTF8.GetBytes(body)).Kind);
    }

    [Fact]
    public async Task Unclassified_403_is_not_a_working_key()
    {
        stub.Responses.Enqueue((403, """{"detail":{"message":"IP not allowed"}}"""));
        var health = await new ElevenLabsAccountService(stub.Client()).TestConnectionAsync(Sentinel, TestContext.Current.CancellationToken);
        Assert.False(health.Ok);
        Assert.Equal(ElevenLabsErrorKind.MissingPermission, health.Failure!.Kind);
    }
}
