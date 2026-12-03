using System.Text.Json.Nodes;
using Diduny.Win.Core.Realtime;
using Diduny.Win.Core.Tests.TestSupport;
using static Diduny.Win.Core.Tests.Infrastructure.ClientIdentityTests;

namespace Diduny.Win.Core.Tests.Realtime;

/// <summary>
/// Session contract tests on shared/api/realtime.*.frames.json (shared/api/README.md, "Sessions"): the fake socket
/// plays the server frames in order, the test records each frame the client sends and compares them with the
/// fixture's client frames (config first, finalize before the empty TEXT frame, binary frames by size), then
/// checks the fixture's expected block.
/// </summary>
public sealed class RealtimeSessionContractTests
{
    [Fact]
    public async Task Dictation_session_matches_the_fixture()
    {
        var options = new RealtimeSessionOptions
        {
            LanguageHints = ["uk", "en"],
            StrictLanguageHints = true,
            EnableSpeakerDiarization = false,
            CleanupFillerWords = ["е-е", "ем", "uh", "um"],
            UserContext = new SpeechUserContext { Terms = ["Diduny"] },
        };
        var session = await Play("realtime.dictation.frames.json", options, RealtimeFinalizeProfile.DictationFast);

        var accumulator = new RealtimeVoiceAccumulator();
        foreach (var batch in session.Harness.TokenBatches)
        {
            accumulator.Process(batch);
        }

        var expected = session.Fixture["expected"]!;
        var finalText = accumulator.BestText(includeProvisional: false);
        Assert.Equal((string)expected["final_text_from_tokens"]!, finalText);
        Assert.Equal((string)expected["text_to_paste"]!, session.Harness.Client.ServerCleanedText ?? finalText);
        Assert.Equal(
            expected["segment_boundaries"]!.AsArray().Select(b => (string)b!),
            session.Harness.Boundaries.Select(b => b.ToString().ToLowerInvariant()));
        Assert.True(session.Result.DidReceiveFinishedSignal);
        Assert.False(session.Result.TimedOut);
    }

    [Fact]
    public async Task Translation_session_matches_the_fixture()
    {
        var options = new RealtimeSessionOptions
        {
            LanguageHints = ["en", "uk"],
            StrictLanguageHints = true,
            EnableSpeakerDiarization = false,
            Translation = new RealtimeTranslationConfig.TwoWay("en", "uk"),
            UserContext = new SpeechUserContext { TranslationTerms = [new SpeechTranslationTerm("застосунок", "app")] },
        };
        var session = await Play("realtime.translation.frames.json", options, RealtimeFinalizeProfile.Safe);

        var backfill = new TranslationTimestampBackfill();
        var accumulator = new RealtimeTranslationAccumulator("en");
        var annotated = new List<RealtimeToken>();
        foreach (var batch in session.Harness.TokenBatches)
        {
            var stamped = backfill.Annotate(batch);
            annotated.AddRange(stamped);
            accumulator.Process(stamped);
        }

        var expected = session.Fixture["expected"]!;
        Assert.Equal((string)expected["original_text"]!, accumulator.OriginalText());
        Assert.Equal((string)expected["translated_text"]!, accumulator.BestText(includeProvisional: false));
        Assert.Equal((string)expected["text_to_paste"]!, session.Harness.Client.ServerCleanedText ?? accumulator.BestText());
        Assert.All(
            annotated.Where(t => t.IsTranslationOutput),
            t => Assert.Equal((int)expected["translation_token_start_ms_backfill"]!, t.StartMs));
        Assert.Equal(
            [RealtimeSegmentBoundary.Endpoint, RealtimeSegmentBoundary.Finalize, RealtimeSegmentBoundary.Endpoint],
            session.Harness.Boundaries);
        Assert.True(session.Result.DidReceiveFinishedSignal);
    }

    private static async Task<PlayedSession> Play(string fixtureName, RealtimeSessionOptions options, RealtimeFinalizeProfile profile)
    {
        var fixture = JsonNode.Parse(await File.ReadAllTextAsync(SharedPath("api", fixtureName), TestContext.Current.CancellationToken))!;
        var frames = fixture["frames"]!.AsArray();
        var socket = new FakeRealtimeSocket(holdUpgrade: true);
        var harness = new RealtimeHarness(new FakeSocketFactory(socket));
        harness.Delays.AutoComplete = d => d == TimeSpan.FromMilliseconds(profile.ControlMessageDelayMs);

        var connect = harness.Client.ConnectAsync(options);
        await Wait.Until(() => socket.UpgradeStarted);
        var released = false;
        var expectedSent = 0;
        Task<RealtimeFinalizeResult>? finalize = null;
        foreach (var frame in frames)
        {
            var json = frame!["json"];
            if ((string)frame["dir"]! == "client")
            {
                expectedSent += 1;
                if ((string)frame["kind"]! == "binary")
                {
                    harness.Client.SendAudio(new byte[(int)frame["bytes"]!]);
                }
                else if (json?["type"] is { } type && (string)type! == "finalize")
                {
                    finalize = harness.Client.FinalizeAsync(profile);
                }

                if (released)
                {
                    await Wait.Until(() => socket.Sent.Count >= expectedSent);
                }

                continue;
            }

            if (!released)
            {
                // Audio so far was captured while connecting; the upgrade completes now.
                socket.ReleaseUpgrade();
                released = true;
                await Wait.Until(() => socket.Sent.Count >= expectedSent);
            }

            var text = json?.ToJsonString() ?? (string)frame["text"]!;
            if (json?["type"] is { } serverType && (string)serverType! == "proxy_ready")
            {
                socket.PushText(text);
                await connect;
            }
            else
            {
                await socket.PushTextAndWait(text);
            }
        }

        Assert.NotNull(finalize);
        var result = await finalize;
        AssertClientFrames(frames, socket.Sent);
        await harness.Client.DisconnectAsync();
        return new PlayedSession(fixture, harness, result);
    }

    private static void AssertClientFrames(JsonArray frames, IReadOnlyList<RealtimeSocketFrame> sent)
    {
        var expected = frames.Where(f => (string)f!["dir"]! == "client").ToList();
        Assert.Equal(expected.Count, sent.Count);

        // The first frame is the config, as JSON (key order does not matter).
        Assert.Equal(RealtimeSocketFrameKind.Text, sent[0].Kind);
        Assert.True(JsonNode.DeepEquals(expected[0]!["json"], JsonNode.Parse(sent[0].Text!)), "config differs from the fixture");

        for (var i = 0; i < expected.Count; i++)
        {
            var frame = expected[i]!;
            if ((string)frame["kind"]! == "binary")
            {
                Assert.Equal(RealtimeSocketFrameKind.Binary, sent[i].Kind);
                Assert.Equal((int)frame["bytes"]!, sent[i].Data!.Length);
            }
            else if (frame["json"] is { } json)
            {
                Assert.Equal(RealtimeSocketFrameKind.Text, sent[i].Kind);
                Assert.True(JsonNode.DeepEquals(json, JsonNode.Parse(sent[i].Text!)), $"frame {i} differs from the fixture");
            }
            else
            {
                Assert.Equal(RealtimeSocketFrameKind.Text, sent[i].Kind);
                Assert.Equal((string)frame["text"]!, sent[i].Text);
            }
        }

        // finalize comes before the end-of-stream frame, which is an EMPTY TEXT frame (never empty binary).
        var finalizeIndex = sent.ToList().FindIndex(f => f.Text == CloudRealtimeClient.FinalizeFrame);
        var emptyIndex = sent.ToList().FindIndex(f => f.Kind == RealtimeSocketFrameKind.Text && f.Text == string.Empty);
        Assert.InRange(finalizeIndex, 1, emptyIndex - 1);
        Assert.DoesNotContain(sent, f => f.Kind == RealtimeSocketFrameKind.Binary && f.Data!.Length == 0);
    }

    private sealed record PlayedSession(JsonNode Fixture, RealtimeHarness Harness, RealtimeFinalizeResult Result);
}
