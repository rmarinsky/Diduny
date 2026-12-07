using System.Text.Json;
using System.Threading.Channels;
using Diduny.Win.Core.Engines;
using Diduny.Win.Core.Engines.ElevenLabs;

namespace Diduny.Win.Core.Tests.Engines;

// Port of: ElevenLabsRealtimeServiceTests (DidunyTests/ElevenLabsRealtimeServiceTests.swift): request shape, auto
// language, audio chunk shape, partial/commit/finalize, server errors, socket drop, connect error. Not ported (the
// Windows transcriber does not do them in P5, noted in ElevenLabsRealtimeTranscriber): keepalive, session-limit and
// drop reconnects (4 tests), periodic commits (2), finalize ignoring an earlier periodic commit, session_started
// after disconnect, testRealtimeModelIsDeclared and testConformsToRealtimeProtocol (Swift registry and protocol).
public sealed class ElevenLabsRealtimeTests
{
    private const string Sentinel = "sk_TEST_SENTINEL_0123456789";

    private sealed class FakeTransport : IRealtimeTextTransport
    {
        private readonly Channel<string?> incoming = Channel.CreateUnbounded<string?>();

        public List<string> Sent { get; } = [];

        public int Closes { get; private set; }

        public IEnumerable<JsonElement> Payloads
        {
            get
            {
                lock (Sent)
                {
                    return [.. Sent.Select(s => JsonDocument.Parse(s).RootElement)];
                }
            }
        }

        public void Push(string message) => incoming.Writer.TryWrite(message);

        public void Drop() => incoming.Writer.TryWrite(null);

        public Task SendAsync(string text, CancellationToken cancellationToken)
        {
            lock (Sent)
            {
                Sent.Add(text);
            }

            return Task.CompletedTask;
        }

        public async Task<string?> ReceiveAsync(CancellationToken cancellationToken) =>
            await incoming.Reader.ReadAsync(cancellationToken);

        public ValueTask DisposeAsync()
        {
            Closes += 1;
            return ValueTask.CompletedTask;
        }
    }

    private readonly FakeTransport socket = new();
    private readonly List<(Uri Url, string Key)> connects = [];

    private ElevenLabsRealtimeTranscriber Make(params string[] hints) => new(Sentinel, hints, (url, key, _) =>
    {
        connects.Add((url, key));
        return Task.FromResult<IRealtimeTextTransport>(socket);
    });

    private static readonly EngineRequest Request = new("uk", false, null);

    private static async Task WaitUntil(Func<bool> condition)
    {
        for (var i = 0; i < 200 && !condition(); i++)
        {
            await Task.Delay(10, TestContext.Current.CancellationToken);
        }

        Assert.True(condition());
    }

    [Fact]
    public async Task Request_shape_uses_header_auth_and_query()
    {
        var url = ElevenLabsRealtimeTranscriber.RequestUrl(["uk", "en"]).AbsoluteUri;
        Assert.StartsWith("wss://api.elevenlabs.io/v1/speech-to-text/realtime?", url, StringComparison.Ordinal);
        Assert.Contains("model_id=scribe_v2_realtime", url, StringComparison.Ordinal);
        Assert.Contains("audio_format=pcm_16000", url, StringComparison.Ordinal);
        Assert.Contains("commit_strategy=manual", url, StringComparison.Ordinal);
        Assert.Contains("language_code=uk", url, StringComparison.Ordinal);
        Assert.Contains("secondary_languages=en", url, StringComparison.Ordinal);
        Assert.DoesNotContain("include_timestamps", url, StringComparison.Ordinal);
        Assert.DoesNotContain(Sentinel, url, StringComparison.Ordinal);

        socket.Push("""{"message_type":"session_started"}""");
        await using var transcriber = Make("uk");
        await transcriber.StartAsync(Request, TestContext.Current.CancellationToken);
        Assert.Equal(Sentinel, connects.Single().Key);
    }

    [Fact]
    public void Auto_language_omits_language_code() =>
        Assert.DoesNotContain("language_code", ElevenLabsRealtimeTranscriber.RequestUrl(["auto"]).AbsoluteUri, StringComparison.Ordinal);

    [Fact]
    public async Task Audio_chunk_shape_and_audio_before_the_session_is_buffered()
    {
        await using var transcriber = Make("uk");
        transcriber.Append(new byte[] { 1, 2 });
        socket.Push("""{"message_type":"session_started"}""");
        await transcriber.StartAsync(Request, TestContext.Current.CancellationToken);
        transcriber.Append(new byte[] { 3, 4 });
        await WaitUntil(() => socket.Payloads.Count() == 2);

        var payloads = socket.Payloads.ToList();
        Assert.Equal(Convert.ToBase64String([1, 2]), payloads[0].GetProperty("audio_base_64").GetString());
        var chunk = payloads[1];
        Assert.Equal("input_audio_chunk", chunk.GetProperty("message_type").GetString());
        Assert.Equal(Convert.ToBase64String([3, 4]), chunk.GetProperty("audio_base_64").GetString());
        Assert.False(chunk.GetProperty("commit").GetBoolean());
        Assert.Equal(16000, chunk.GetProperty("sample_rate").GetInt32());
        Assert.False(chunk.TryGetProperty("previous_text", out _));
    }

    [Fact]
    public async Task Partial_replaces_and_commit_appends_then_finalize()
    {
        var texts = new List<(string Committed, string Provisional)>();
        await using var transcriber = Make("uk");
        transcriber.TextChanged += (c, p) =>
        {
            lock (texts)
            {
                texts.Add((c, p));
            }
        };
        socket.Push("""{"message_type":"session_started"}""");
        await transcriber.StartAsync(Request, TestContext.Current.CancellationToken);

        socket.Push("""{"message_type":"partial_transcript","text":"hel"}""");
        socket.Push("""{"message_type":"partial_transcript","text":""}""");
        socket.Push("""{"message_type":"partial_transcript","text":"hello"}""");
        socket.Push("""{"message_type":"committed_transcript","text":"Hello."}""");
        socket.Push("""{"message_type":"something_new"}""");
        await WaitUntil(() => texts.Count == 3);
        Assert.Equal([(string.Empty, "hel"), (string.Empty, "hello"), ("Hello.", string.Empty)], texts);

        var finish = transcriber.FinishAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        await WaitUntil(() => socket.Payloads.Any(p => p.GetProperty("commit").GetBoolean()));
        socket.Push("""{"message_type":"committed_transcript","text":"World"}""");
        Assert.Equal("Hello. World", await finish);

        var commits = socket.Payloads.Where(p => p.GetProperty("commit").GetBoolean()).ToList();
        Assert.Single(commits);
        Assert.Equal(string.Empty, commits[0].GetProperty("audio_base_64").GetString());
        Assert.Equal(1, socket.Closes);
    }

    [Theory]
    [InlineData("auth_error", EngineFailure.NeedsKey)]
    [InlineData("quota_exceeded", EngineFailure.NoQuota)]
    [InlineData("unaccepted_terms", ElevenLabsErrorKind.TermsNotAccepted)]
    [InlineData("rate_limited", ElevenLabsErrorKind.RateLimited)]
    [InlineData("commit_throttled", ElevenLabsErrorKind.RateLimited)]
    [InlineData("queue_overflow", ElevenLabsErrorKind.RateLimited)]
    [InlineData("resource_exhausted", ElevenLabsErrorKind.RateLimited)]
    [InlineData("input_error", ElevenLabsErrorKind.SessionEnded)]
    [InlineData("invalid_request", ElevenLabsErrorKind.SessionEnded)]
    [InlineData("chunk_size_exceeded", ElevenLabsErrorKind.SessionEnded)]
    [InlineData("insufficient_audio_activity", ElevenLabsErrorKind.SessionEnded)]
    [InlineData("transcriber_error", ElevenLabsErrorKind.SessionEnded)]
    [InlineData("error", ElevenLabsErrorKind.SessionEnded)]
    public async Task Each_server_error_ends_the_session_with_the_mapped_error_and_no_reconnect(string type, object expected)
    {
        var mapped = ElevenLabsRealtimeTranscriber.ErrorFor(type)!;
        if (expected is ElevenLabsErrorKind kind)
        {
            Assert.Equal(kind, mapped.Kind);
        }

        var failures = new List<EngineFailure>();
        await using var transcriber = Make("uk");
        transcriber.Failed += failures.Add;
        socket.Push("""{"message_type":"session_started"}""");
        await transcriber.StartAsync(Request, TestContext.Current.CancellationToken);
        socket.Push($$"""{"message_type":"{{type}}","error":"details"}""");
        await WaitUntil(() => failures.Count == 1);

        Assert.Equal(expected is EngineFailure failure ? failure : mapped.Failure, failures[0]);
        Assert.Single(connects);
    }

    [Fact]
    public async Task Socket_drop_keeps_committed_text_and_does_not_reconnect()
    {
        var failures = new List<EngineFailure>();
        await using var transcriber = Make("uk");
        transcriber.Failed += failures.Add;
        socket.Push("""{"message_type":"session_started"}""");
        await transcriber.StartAsync(Request, TestContext.Current.CancellationToken);
        socket.Push("""{"message_type":"committed_transcript","text":"kept"}""");
        socket.Drop();
        await WaitUntil(() => failures.Count == 1);

        Assert.Equal(EngineFailure.NoInternet, failures[0]);
        Assert.Equal("kept", await transcriber.FinishAsync(TimeSpan.FromSeconds(1), TestContext.Current.CancellationToken));
        Assert.Single(connects);
    }

    [Fact]
    public async Task Connect_fails_with_the_mapped_error_when_the_first_message_is_an_error()
    {
        await using var transcriber = Make("uk");
        socket.Push("""{"message_type":"auth_error","error":"bad key"}""");
        var error = await Assert.ThrowsAsync<EngineFailureException>(() => transcriber.StartAsync(Request, TestContext.Current.CancellationToken));
        Assert.Equal(EngineFailure.NeedsKey, error.Failure);
        Assert.DoesNotContain(Sentinel, error.ToString(), StringComparison.Ordinal);
        Assert.Equal(1, socket.Closes);
    }
}
