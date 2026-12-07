using System.Text.Json.Nodes;
using Diduny.Win.Core.Realtime;
using Diduny.Win.Core.Tests.TestSupport;

namespace Diduny.Win.Core.Tests.Realtime;

// Port of: AuthServiceTests.test_realtimeUpgradeSendsTokenInHeaderNeverInURL (DidunyTests/AuthServiceTests.swift),
// SettingsStorageProviderTests.test_realtimeTranslationConfig_includesTwoWayPayloadAndStrictLanguageHints
// (DidunyTests/SettingsStorageProviderTests.swift), and the stop contract of CloudTranscriptionServiceE2ETests.
// Skipped: CloudTranscriptionServiceE2ETests (a real local WebSocket server; the fake socket covers the same
// frames here), MeetingLiveLibraryRowTests.test_delayedCloudUsageRejection_staysBoundToOriginalMeetingCallback
// (AppDelegate meeting wiring; the Windows client reports a 402 synchronously to its own events).
// The rest are new Windows tests of spec 07 section 8 and spec 01 section 3.5.
public sealed class CloudRealtimeClientTests
{
    private static readonly TimeSpan TwoSeconds = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan FourSeconds = TimeSpan.FromSeconds(4);
    private static readonly TimeSpan EightSeconds = TimeSpan.FromSeconds(8);

    [Fact]
    public async Task Upgrade_sends_the_token_in_the_header_never_in_the_url()
    {
        var harness = new RealtimeHarness();
        var socket = await harness.ConnectReady();

        Assert.Equal("wss://proxy.test/api/v1/realtime", socket.Uri!.ToString());
        Assert.DoesNotContain("access-token", socket.Uri.ToString(), StringComparison.Ordinal);
        Assert.Equal("Bearer access-token", socket.Header("Authorization"));
        Assert.Equal("windows", socket.Header("X-App-Platform"));
        Assert.Equal("1.0.0", socket.Header("X-App-Version"));
        Assert.Matches("^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$", socket.Header("X-Request-Id"));
        Assert.Equal(socket.Header("X-Request-Id"), harness.Client.RequestId);
        Assert.Equal([RealtimeConnectionStatus.Connecting, RealtimeConnectionStatus.Connected], harness.Statuses);
    }

    [Theory]
    [InlineData("https://proxy.test", "wss://proxy.test/api/v1/realtime")]
    [InlineData("http://localhost:3000/", "ws://localhost:3000/api/v1/realtime")]
    [InlineData("ftp://proxy.test", null)]
    public void WebSocket_url_comes_from_the_proxy_base(string proxyBase, string? expected) =>
        Assert.Equal(expected, CloudRealtimeClient.MakeWebSocketUri(proxyBase)?.ToString());

    [Fact]
    public void Upgrade_without_a_token_has_no_authorization_header()
    {
        var headers = CloudRealtimeClient.MakeUpgradeHeaders(RealtimeHarness.Identity, null, "id");
        Assert.DoesNotContain(headers, h => h.Key == "Authorization");
        Assert.Contains(headers, h => h.Key == "X-Request-Id" && h.Value == "id");
    }

    [Fact]
    public void Translation_config_has_the_two_way_payload_and_strict_hints()
    {
        var config = CloudRealtimeClient.MakeConnectionConfig(new RealtimeSessionOptions
        {
            LanguageHints = ["en", "uk"],
            StrictLanguageHints = false,
            Translation = new RealtimeTranslationConfig.TwoWay("en", "uk"),
            EnableSpeakerDiarization = false,
        });

        Assert.True(JsonNode.DeepEquals(new JsonArray("en", "uk"), config["language_hints"]));
        Assert.True((bool)config["language_hints_strict"]!);
        Assert.Equal("two_way", (string)config["translation"]!["type"]!);
        Assert.Equal("en", (string)config["translation"]!["language_a"]!);
        Assert.Equal("uk", (string)config["translation"]!["language_b"]!);
    }

    [Fact]
    public void One_way_config_and_no_hints()
    {
        var config = CloudRealtimeClient.MakeConnectionConfig(new RealtimeSessionOptions
        {
            Translation = new RealtimeTranslationConfig.OneWay("de"),
        });

        Assert.False(config.ContainsKey("language_hints"));
        Assert.False(config.ContainsKey("language_hints_strict"));
        Assert.False(config.ContainsKey("cleanup"));
        Assert.True((bool)config["enable_speaker_diarization"]!);
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse("""{"type":"one_way","target_language":"de"}"""), config["translation"]));
    }

    [Fact]
    public async Task Proxy_ready_timeout_fails_the_connect_after_10_seconds()
    {
        var harness = new RealtimeHarness();
        var connect = harness.Client.ConnectAsync(new RealtimeSessionOptions());

        await harness.Delays.Fire(CloudRealtimeClient.ProxyReadyTimeout);

        var error = await Assert.ThrowsAsync<RealtimeTranscriptionException>(() => connect);
        Assert.Equal(RealtimeErrorKind.ConnectionFailed, error.Kind);
        var socket = harness.Factory.Created.Single();
        Assert.Equal(CloudRealtimeClient.NormalCloseCode, socket.ClosedWith);
        Assert.Equal(RealtimeConnectionStatus.Disconnected, harness.Statuses[^1]);
        Assert.DoesNotContain(harness.Statuses, s => s is RealtimeConnectionStatus.ReconnectingStatus);
    }

    [Fact]
    public async Task Error_frame_before_proxy_ready_fails_the_connect_at_once()
    {
        var harness = new RealtimeHarness();
        var connect = harness.Client.ConnectAsync(new RealtimeSessionOptions());
        await Wait.Until(() => harness.Factory.Created.Count == 1 && harness.Factory.Created[0].Sent.Count == 1);

        harness.Factory.Created[0].PushText("""{"error":"engine unavailable"}""");

        var error = await Assert.ThrowsAsync<RealtimeTranscriptionException>(() => connect);
        Assert.Equal(RealtimeErrorKind.ConnectionFailed, error.Kind);
        // The status arrives on the receive loop and can land just after the connect task faults.
        await Wait.Until(() => harness.Statuses.Contains(RealtimeConnectionStatus.Failed(RealtimeFailureReason.ProxyError)));
        Assert.Single(harness.Errors);
        Assert.False(harness.Delays.HasPending(CloudRealtimeClient.ProxyReadyTimeout));
    }

    [Fact]
    public async Task Engine_error_frame_reports_failed()
    {
        var harness = new RealtimeHarness();
        var socket = await harness.ConnectReady();

        await socket.PushTextAndWait("""{"errorCode":"400","message":"bad audio"}""");

        Assert.Equal(RealtimeConnectionStatus.Failed(RealtimeFailureReason.EngineError), harness.Statuses[^1]);
        Assert.Contains("400", Assert.Single(harness.Errors).Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Close_1001_ends_the_session_without_error_or_reconnect()
    {
        var harness = new RealtimeHarness();
        var socket = await harness.ConnectReady();

        socket.PushClose(CloudRealtimeClient.GoingAwayCloseCode);
        await Wait.Until(() => harness.Boundaries.Count == 1);

        Assert.Equal(RealtimeSegmentBoundary.Endpoint, harness.Boundaries[0]);
        Assert.Equal(RealtimeConnectionStatus.Disconnected, harness.Statuses[^1]);
        Assert.Empty(harness.Errors);
        Assert.DoesNotContain(harness.Statuses, s => s is RealtimeConnectionStatus.ReconnectingStatus);
        Assert.DoesNotContain(TwoSeconds, harness.Delays.Requested);
        Assert.Single(harness.Factory.Created);
    }

    [Fact]
    public async Task Drops_reconnect_after_2_4_and_8_seconds_then_fail()
    {
        var harness = new RealtimeHarness();
        var socket = await harness.ConnectReady();

        socket.PushDrop();
        await harness.Delays.Fire(TwoSeconds);
        await harness.Delays.Fire(FourSeconds);
        await harness.Delays.Fire(EightSeconds);
        await Wait.Until(() => harness.Statuses[^1] is RealtimeConnectionStatus.FailedStatus);

        Assert.Equal(RealtimeConnectionStatus.Failed(RealtimeFailureReason.ReconnectExhausted), harness.Statuses[^1]);
        Assert.Equal(
            [TwoSeconds, FourSeconds, EightSeconds],
            harness.Delays.Requested.Where(d => d != CloudRealtimeClient.ProxyReadyTimeout));
        Assert.Equal(
            [1, 2, 3],
            harness.Statuses.OfType<RealtimeConnectionStatus.ReconnectingStatus>().Select(s => s.Attempt));
        Assert.Equal(4, harness.Factory.Created.Count);
    }

    [Theory]
    [InlineData(402, RealtimeErrorKind.UsageLimitExceeded, RealtimeFailureReason.UsageLimit)]
    [InlineData(426, RealtimeErrorKind.UpgradeRequired, RealtimeFailureReason.UpgradeRequired)]
    public async Task Refused_reconnect_with_402_or_426_stops(int status, RealtimeErrorKind kind, RealtimeFailureReason reason)
    {
        var harness = new RealtimeHarness(new FakeSocketFactory(new FakeRealtimeSocket(), new FakeRealtimeSocket(refuseWith: status)));
        var socket = await harness.ConnectReady();

        socket.PushDrop();
        await harness.Delays.Fire(TwoSeconds);
        await Wait.Until(() => harness.Statuses[^1] is RealtimeConnectionStatus.FailedStatus);

        Assert.Equal(RealtimeConnectionStatus.Failed(reason), harness.Statuses[^1]);
        Assert.Equal(kind, Assert.Single(harness.Errors).Kind);
        Assert.DoesNotContain(FourSeconds, harness.Delays.Requested);
        Assert.Equal(2, harness.Factory.Created.Count);
    }

    [Theory]
    [InlineData(402, RealtimeErrorKind.UsageLimitExceeded)]
    [InlineData(426, RealtimeErrorKind.UpgradeRequired)]
    public async Task Refused_first_connect_with_402_or_426_throws(int status, RealtimeErrorKind kind)
    {
        var harness = new RealtimeHarness(new FakeSocketFactory(new FakeRealtimeSocket(refuseWith: status)));

        var error = await Assert.ThrowsAsync<RealtimeTranscriptionException>(() => harness.Client.ConnectAsync(new RealtimeSessionOptions()));

        Assert.Equal(kind, error.Kind);
        Assert.Single(harness.Factory.Created);
    }

    [Fact]
    public async Task Usage_limit_402_carries_the_cached_numbers()
    {
        var harness = new RealtimeHarness(
            new FakeSocketFactory(new FakeRealtimeSocket(refuseWith: 402)),
            cachedUsage: () => new RealtimeUsage(UsedHours: 4.5, LimitHours: 5, RemainingMs: 1000, HasUnlimitedAccess: false));

        var error = await Assert.ThrowsAsync<RealtimeTranscriptionException>(() => harness.Client.ConnectAsync(new RealtimeSessionOptions()));

        Assert.Equal(4.5, error.UsedHours);
        Assert.Equal(5, error.LimitHours);
    }

    [Fact]
    public async Task Used_up_cached_quota_fails_before_any_socket()
    {
        var harness = new RealtimeHarness(cachedUsage: () => new RealtimeUsage(2, null, 0, HasUnlimitedAccess: false));

        var error = await Assert.ThrowsAsync<RealtimeTranscriptionException>(() => harness.Client.ConnectAsync(new RealtimeSessionOptions()));

        Assert.Equal(RealtimeErrorKind.UsageLimitExceeded, error.Kind);
        Assert.Equal(RealtimeTranscriptionException.FreeCloudLimitHours, error.LimitHours);
        Assert.Empty(harness.Factory.Created);
    }

    [Fact]
    public async Task Upgrade_401_refreshes_the_token_once_and_connects_again()
    {
        var calls = new List<bool>();
        var harness = new RealtimeHarness(
            new FakeSocketFactory(new FakeRealtimeSocket(refuseWith: 401), new FakeRealtimeSocket()),
            accessToken: (force, _) =>
            {
                lock (calls)
                {
                    calls.Add(force);
                }

                return Task.FromResult<string?>(force ? "fresh-token" : "stale-token");
            });

        var socket = await harness.ConnectReady();

        Assert.Equal([false, true], calls);
        Assert.Equal("Bearer stale-token", harness.Factory.Created[0].Header("Authorization"));
        Assert.Equal("Bearer fresh-token", socket.Header("Authorization"));
        Assert.Equal(RealtimeConnectionStatus.Connected, harness.Statuses[^1]);
    }

    [Fact]
    public async Task Second_401_means_the_session_expired()
    {
        var harness = new RealtimeHarness(
            new FakeSocketFactory(new FakeRealtimeSocket(refuseWith: 401), new FakeRealtimeSocket(refuseWith: 401)));

        var error = await Assert.ThrowsAsync<RealtimeTranscriptionException>(() => harness.Client.ConnectAsync(new RealtimeSessionOptions()));

        Assert.Equal(RealtimeErrorKind.SessionExpired, error.Kind);
        Assert.Equal(2, harness.Factory.Created.Count);
    }

    [Fact]
    public async Task Cleaned_frame_is_ignored_after_a_reconnect()
    {
        var harness = new RealtimeHarness(new FakeSocketFactory(new FakeRealtimeSocket(), new FakeRealtimeSocket()));
        var options = new RealtimeSessionOptions { LanguageHints = ["uk"], CleanupFillerWords = ["ем"] };
        var first = await harness.ConnectReady(options);
        await first.PushTextAndWait("""{"type":"cleaned","text":"before"}""");
        Assert.Equal("before", harness.Client.ServerCleanedText);

        first.PushDrop();
        await harness.Delays.Fire(TwoSeconds);
        var second = await harness.AnswerProxyReady(1);
        await Wait.Until(() => harness.Statuses[^1] == RealtimeConnectionStatus.Connected);
        await second.PushTextAndWait("""{"type":"cleaned","text":"after"}""");

        Assert.Null(harness.Client.ServerCleanedText);
        // The reconnect sends the same config again.
        Assert.Equal(first.Sent[0].Text, second.Sent[0].Text);
        Assert.Equal(
            [
                RealtimeConnectionStatus.Connecting, RealtimeConnectionStatus.Connected,
                RealtimeConnectionStatus.Reconnecting(1), RealtimeConnectionStatus.Connecting, RealtimeConnectionStatus.Connected,
            ],
            harness.Statuses);
    }

    [Fact]
    public async Task Pre_connect_audio_follows_the_config_in_order()
    {
        var socket = new FakeRealtimeSocket(holdUpgrade: true);
        var harness = new RealtimeHarness(new FakeSocketFactory(socket));
        harness.Client.SendAudio([9]); // before the session: dropped

        var connect = harness.Client.ConnectAsync(new RealtimeSessionOptions());
        await Wait.Until(() => socket.UpgradeStarted);
        harness.Client.SendAudio([1]);
        harness.Client.SendAudio([2, 2]);
        harness.Client.SendAudio([3, 3, 3]);
        socket.ReleaseUpgrade();
        await Wait.Until(() => socket.Sent.Count == 4);
        harness.Client.SendAudio([4, 4, 4, 4]);
        socket.PushText(RealtimeHarness.ProxyReady);
        await connect;
        await Wait.Until(() => socket.Sent.Count == 5);

        Assert.Equal(RealtimeSocketFrameKind.Text, socket.Sent[0].Kind);
        Assert.Equal([1, 2, 3, 4], socket.Sent.Skip(1).Select(f => f.Data!.Length));
        Assert.All(socket.Sent.Skip(1), f => Assert.Equal(f.Data!.Length, f.Data[0]));
    }

    [Fact]
    public async Task Audio_during_the_reconnect_backoff_reaches_the_new_socket_after_its_config()
    {
        var harness = new RealtimeHarness(new FakeSocketFactory(new FakeRealtimeSocket(), new FakeRealtimeSocket()));
        var first = await harness.ConnectReady();
        first.PushDrop();
        await Wait.Until(() => harness.Statuses[^1] is RealtimeConnectionStatus.ReconnectingStatus);

        harness.Client.SendAudio(new byte[3200]);
        harness.Client.SendAudio(new byte[1600]);
        await harness.Delays.Fire(TwoSeconds);
        var second = await harness.AnswerProxyReady(1);
        await Wait.Until(() => second.Sent.Count == 3);

        Assert.Equal(RealtimeSocketFrameKind.Text, second.Sent[0].Kind);
        Assert.Equal([3200, 1600], second.Sent.Skip(1).Select(f => f.Data!.Length));
    }

    [Fact]
    public async Task Disconnect_during_the_backoff_cancels_the_reconnect()
    {
        var harness = new RealtimeHarness();
        var socket = await harness.ConnectReady();
        socket.PushDrop();
        await Wait.Until(() => harness.Delays.HasPending(TwoSeconds));

        await harness.Client.DisconnectAsync();

        Assert.False(harness.Delays.HasPending(TwoSeconds));
        Assert.Single(harness.Factory.Created);
        Assert.Equal(RealtimeConnectionStatus.Disconnected, harness.Statuses[^1]);
    }

    [Fact]
    public async Task Drop_after_stop_does_not_reconnect()
    {
        var harness = new RealtimeHarness();
        var socket = await harness.ConnectReady();
        var finalize = harness.Client.FinalizeAsync(RealtimeFinalizeProfile.DictationFast);
        await Wait.Until(() => socket.Sent.Count == 3);

        socket.PushDrop();
        await Wait.Until(() => harness.Statuses[^1] == RealtimeConnectionStatus.Disconnected);
        // [Win] The drop ends the finalize wait at once; the 1.2 s timeout never fires.
        var result = await finalize;

        Assert.False(result.TimedOut);
        Assert.False(result.DidReceiveFinishedSignal);
        Assert.True(result.QuietWindowReached);
        Assert.Equal("dictation_fast", result.ProfileName);
        Assert.DoesNotContain(harness.Statuses, s => s is RealtimeConnectionStatus.ReconnectingStatus);
    }

    [Fact]
    public async Task Error_frame_during_finalize_ends_the_wait_at_once()
    {
        var harness = new RealtimeHarness();
        var socket = await harness.ConnectReady();
        var finalize = harness.Client.FinalizeAsync(RealtimeFinalizeProfile.DictationFast);
        await Wait.Until(() => socket.Sent.Count == 3);

        socket.PushText("""{"errorCode":"400","message":"no audio"}""");
        var result = await finalize;

        Assert.False(result.TimedOut);
        Assert.False(result.DidReceiveFinishedSignal);
    }

    [Fact]
    public async Task Finalize_counts_the_tokens_after_finalize_and_ends_on_finished()
    {
        var clock = new ManualScheduler();
        var harness = new RealtimeHarness(clock: clock);
        var socket = await harness.ConnectReady();
        var finalize = harness.Client.FinalizeAsync(RealtimeFinalizeProfile.DictationFast);
        await Wait.Until(() => socket.Sent.Count == 3);

        clock.Advance(0.25);
        socket.PushText("""{"tokens":[{"text":"last","is_final":true},{"text":" words","is_final":true}],"finished":true}""");
        var result = await finalize;

        Assert.True(result.DidReceiveFinishedSignal);
        Assert.False(result.TimedOut);
        Assert.Equal(2, result.TokensAfterFinalize);
        Assert.Equal("last words".Length, result.CharactersAfterFinalize);
        Assert.Equal(250, result.DurationMs);
        Assert.Equal(CloudRealtimeClient.FinalizeFrame, socket.Sent[1].Text);
        Assert.Equal(string.Empty, socket.Sent[2].Text);
    }

    [Fact]
    public async Task Finalize_without_a_connection_is_skipped()
    {
        var harness = new RealtimeHarness();
        var result = await harness.Client.FinalizeAsync(RealtimeFinalizeProfile.Safe);

        Assert.Equal(RealtimeFinalizeResult.Skipped with { ProfileName = "safe" }, result);
        Assert.Empty(harness.Factory.Created);
    }

    [Fact]
    public void Finalize_profiles_match_the_spec()
    {
        Assert.Equal(new RealtimeFinalizeProfile("safe", 350, 5.0, 0.35), RealtimeFinalizeProfile.Safe);
        Assert.Equal(new RealtimeFinalizeProfile("dictation_fast", 0, 1.2, 0.18), RealtimeFinalizeProfile.DictationFast);
        Assert.Equal(TimeSpan.FromSeconds(30), CloudRealtimeClient.PingInterval);
        Assert.Equal(TimeSpan.FromSeconds(10), CloudRealtimeClient.ProxyReadyTimeout);
    }

    [Fact]
    public async Task Boundaries_split_token_batches_in_order()
    {
        var harness = new RealtimeHarness();
        var socket = await harness.ConnectReady();

        await socket.PushTextAndWait("""{"words":[{"word":"a","isFinal":true},{"token":" <END> ","final":"yes"},{"text":"b"},{"text":""}]}""");

        Assert.Equal(2, harness.TokenBatches.Count);
        Assert.Equal("a", Assert.Single(harness.TokenBatches[0]).Text);
        Assert.False(Assert.Single(harness.TokenBatches[1]).IsFinal);
        Assert.Equal([RealtimeSegmentBoundary.Endpoint], harness.Boundaries);
    }
}
