using Diduny.Win.Core.Engines;
using Diduny.Win.Core.Engines.Switch;
using Diduny.Win.Core.Meetings;
using Diduny.Win.Core.Realtime;
using static Diduny.Win.Core.Meetings.MeetingEngineIds;

namespace Diduny.Win.Core.Tests.Engines;

// Port of: DictationEngineSwitchTests (DidunyTests/DictationEngineSwitchTests.swift). Apple Speech is Mac only, so the
// live second engine is ElevenLabs (live), and the local engines are Whisper and Parakeet.
public sealed class DictationEngineSwitchTests
{
    private sealed class FakeSession(MeetingEngineTarget target) : IEngineSession
    {
        private readonly TaskCompletionSource connect = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int bytes;

        public MeetingEngineTarget Target { get; } = target;

        public int Bytes => Volatile.Read(ref bytes);

        public int Cancels { get; private set; }

        public int Finishes { get; private set; }

        public Action<byte[]> AudioConsumer => data => Interlocked.Add(ref bytes, data.Length);

        public Task StartAsync(CancellationToken cancellationToken) => connect.Task;

        public void Resolve(Exception? error = null)
        {
            if (error is null)
            {
                connect.TrySetResult();
            }
            else
            {
                connect.TrySetException(error);
            }
        }

        public Task<bool> FinishAsync(TimeSpan? cap)
        {
            Finishes++;
            return Task.FromResult(true);
        }

        public Task CancelAsync()
        {
            Cancels++;
            return Task.CompletedTask;
        }
    }

    private sealed class Harness
    {
        private readonly Action<byte[]> tap;
        private int startBytes;

        public Harness(MeetingEngineTarget? start = null, string startText = "hello there")
        {
            Switcher = new DictationEngineSwitcher(
                start ?? MeetingEngineTarget.Live(DidunyCloud),
                () =>
                {
                    StartStops++;
                    return Task.FromResult(new RealtimeSessionStopResult(startText, startText, null, RealtimeFinalizeResult.Skipped));
                },
                () => Task.CompletedTask,
                new DictationSwitchEnvironment
                {
                    Readiness = _ => ReadinessFailure,
                    MakeSession = (target, _) =>
                    {
                        var made = (new FakeSession(target), new DictationSpanSink());
                        Made.Add(made);
                        return made;
                    },
                    DidCut = Cuts.Add,
                    // The connect budget never runs out in a test.
                    Delay = (_, _) => new TaskCompletionSource().Task,
                });
            tap = Switcher.AudioCallback(data => Interlocked.Add(ref startBytes, data.Length));
        }

        public DictationEngineSwitcher Switcher { get; }

        public List<(FakeSession Session, DictationSpanSink Sink)> Made { get; } = [];

        public int StartStops { get; private set; }

        public List<MeetingEngineTarget> Cuts { get; } = [];

        public EngineFailure? ReadinessFailure { get; set; }

        public int StartBytes => Volatile.Read(ref startBytes);

        /// <summary>16 kHz mono 16-bit: <paramref name="frames"/> frames.</summary>
        public void Feed(int frames) => tap(new byte[frames * 2]);
    }

    private static MeetingEngineTarget Live(string engine) => MeetingEngineTarget.Live(engine);

    private static MeetingEngineTarget AfterStop(string engine) => MeetingEngineTarget.AfterStopOnly(engine);

    private static async Task Eventually(Func<bool> condition)
    {
        for (var i = 0; i < 400 && !condition(); i++)
        {
            await Task.Delay(5, TestContext.Current.CancellationToken);
        }
    }

    // MARK: - State machine

    [Fact]
    public async Task A_pick_connects_while_the_old_engine_keeps_the_audio_then_cuts_at_ready()
    {
        var harness = new Harness();
        harness.Feed(50);
        harness.Switcher.Click(Live(ElevenLabs));
        Assert.True(harness.Switcher.Controller?.Machine.IsConnecting);
        Assert.Equal(Live(ElevenLabs), harness.Switcher.Selected);
        harness.Feed(30);
        Assert.Equal(160, harness.StartBytes);
        Assert.Equal(0, harness.Made[0].Session.Bytes);

        harness.Made[0].Session.Resolve();
        await Eventually(() => harness.Cuts.Count > 0); // The cut is reported after the history grows.
        Assert.True(harness.Switcher.DidSwitch);
        Assert.Equal([Live(ElevenLabs)], harness.Cuts);
        Assert.Equal([0, 80], harness.Switcher.History.Select(span => span.StartFrame));
        harness.Feed(20);
        Assert.Equal(160, harness.StartBytes);
        Assert.Equal(40, harness.Made[0].Session.Bytes);
        await Eventually(() => harness.StartStops == 1);
        Assert.Equal(1, harness.StartStops); // The old engine's tail is finished, once.
    }

    [Fact]
    public async Task Text_so_far_comes_first_the_new_engines_after_it_nothing_repeated_at_the_cut()
    {
        var harness = new Harness(startText: "hello there");
        harness.Switcher.Click(Live(ElevenLabs));
        harness.Made[0].Session.Resolve();
        await Eventually(() => harness.Cuts.Count > 0); // The cut is reported after the history grows.
        harness.Made[0].Sink.Add([new RealtimeToken("general ", true), new RealtimeToken("kenobi", false)]);
        await harness.Switcher.ShutdownAsync(finalize: true);

        var start = await harness.Switcher.StartResultAsync();
        var later = harness.Switcher.LaterSpanTexts;
        var texts = DictationSwitchPlan.Parts(harness.Switcher.History).Select(part => part switch
        {
            SwitchPart.Live { Span: 0 } => start?.Text ?? string.Empty,
            SwitchPart.Live live => later.GetValueOrDefault(live.Span)?.Text ?? string.Empty,
            _ => string.Empty,
        });
        Assert.Equal("hello there general kenobi", DictationSwitchPlan.Compose(texts));
        Assert.Equal(1, harness.Made[0].Session.Finishes);
    }

    [Fact]
    public async Task A_failed_connect_keeps_the_old_engine_and_its_audio_with_a_reason()
    {
        var harness = new Harness();
        harness.Switcher.Click(Live(ElevenLabs));
        harness.Made[0].Session.Resolve(new HttpRequestException("offline"));
        await Eventually(() => harness.Switcher.Controller?.Machine.IsConnecting == false);
        var machine = harness.Switcher.Controller!.Machine;
        Assert.Equal(Live(DidunyCloud), machine.Running);
        Assert.Equal(Live(DidunyCloud), machine.Selected);
        Assert.Equal(EngineFailure.NoInternet, machine.Failure);
        Assert.False(harness.Switcher.DidSwitch);
        harness.Feed(10);
        Assert.Equal(20, harness.StartBytes);
        Assert.Equal(0, harness.StartStops);
    }

    [Fact]
    public void A_failed_pre_check_connects_nothing()
    {
        var harness = new Harness { ReadinessFailure = EngineFailure.SignedOut };
        harness.Switcher.Click(Live(Whisper));
        Assert.Empty(harness.Made);
        Assert.Equal(EngineFailure.SignedOut, harness.Switcher.Controller?.Machine.Failure);
        Assert.False(harness.Switcher.DidSwitch);
    }

    [Fact]
    public async Task A_connect_that_returns_after_a_newer_pick_cancels_itself_and_never_cuts()
    {
        var harness = new Harness();
        harness.Switcher.Click(Live(ElevenLabs));
        harness.Switcher.Click(Live(Whisper));
        Assert.Equal(2, harness.Made.Count);
        await Eventually(() => harness.Made[0].Session.Cancels == 1);
        harness.Made[0].Session.Resolve();
        await Eventually(() => harness.Made[0].Session.Cancels == 2);
        Assert.Equal(2, harness.Made[0].Session.Cancels);
        Assert.False(harness.Switcher.DidSwitch);
        harness.Made[1].Session.Resolve();
        await Eventually(() => harness.Cuts.Count > 0); // The cut is reported after the history grows.
        Assert.Equal([Live(Whisper)], harness.Cuts);
    }

    [Fact]
    public void A_local_pick_stays_local_its_own_session_or_its_own_engine_after_Stop()
    {
        var harness = new Harness();
        harness.Switcher.Click(Live(Whisper));
        Assert.Equal([Live(Whisper)], harness.Made.Select(made => made.Session.Target));

        var parakeet = DictationSwitchPlan.Target(Parakeet, elevenLabsLive: false, translating: false);
        Assert.Equal(AfterStop(Parakeet), parakeet);
        var other = new Harness();
        other.Feed(40);
        other.Switcher.Click(parakeet);
        Assert.Empty(other.Made); // No session, no network.
        Assert.Equal([AfterStop(Parakeet)], other.Cuts);
        Assert.Equal(
            [new SwitchPart.Live(0), new SwitchPart.AfterStop(1, Parakeet, 40, null)],
            DictationSwitchPlan.Parts(other.Switcher.History));
        Assert.True(DictationSwitchPlan.RunsLocally(Parakeet));
        Assert.True(DictationSwitchPlan.RunsLocally(Whisper));
        Assert.False(DictationSwitchPlan.RunsLocally(ElevenLabs));
        Assert.False(DictationSwitchPlan.RunsLocally(DidunyCloud));
        Assert.Equal(AfterStop(Whisper), DictationSwitchPlan.Target(Whisper, elevenLabsLive: false, translating: true));
    }

    [Fact]
    public async Task Stop_while_connecting_cancels_the_switch_and_finishes_the_old_engine()
    {
        var harness = new Harness();
        harness.Switcher.Click(Live(ElevenLabs));
        await harness.Switcher.ShutdownAsync(finalize: true);
        await Eventually(() => harness.Made[0].Session.Cancels >= 1);
        Assert.True(harness.Made[0].Session.Cancels >= 1);
        Assert.Equal(1, harness.StartStops);
        Assert.False(harness.Switcher.DidSwitch);
        Assert.Equal("hello there", (await harness.Switcher.StartResultAsync())?.Text);
        harness.Made[0].Session.Resolve();
        await Eventually(() => harness.Made[0].Session.Cancels >= 2);
        Assert.False(harness.Switcher.DidSwitch);
    }

    [Fact]
    public void Without_a_pick_nothing_changes_no_controller_the_audio_goes_where_it_went()
    {
        var harness = new Harness();
        harness.Feed(100);
        Assert.False(harness.Switcher.IsActive);
        Assert.Equal(200, harness.StartBytes);
        Assert.Equal(100, harness.Switcher.CapturedFrames);
    }

    // MARK: - Plan

    [Fact]
    public void Whisper_and_after_Stop_spans_are_transcribed_from_their_own_audio()
    {
        MeetingEngineSpan[] history =
        [
            new(Live(DidunyCloud), 0),
            new(Live(Whisper), 100),
            new(AfterStop(Parakeet), 300),
        ];
        Assert.Equal(
            [new SwitchPart.Live(0), new SwitchPart.AfterStop(1, Whisper, 100, 300), new SwitchPart.AfterStop(2, Parakeet, 300, null)],
            DictationSwitchPlan.Parts(history));
    }

    [Fact]
    public void Compose_trims_and_skips_empty_parts() =>
        Assert.Equal("one two three", DictationSwitchPlan.Compose([" one two ", string.Empty, "three"]));

    [Fact]
    public void A_WAV_slice_holds_exactly_the_frames_after_the_cut()
    {
        var pcm = Enumerable.Range(0, 10).SelectMany(i => new[] { (byte)i, (byte)0 }).ToArray();
        var wav = WavSlice.WavFile(pcm);
        var slice = WavSlice.Slice(wav, 4, null);
        Assert.NotNull(slice);
        Assert.Equal(44 + 12, slice.Length);
        Assert.Equal(pcm[^12..], slice[^12..]);
        Assert.Equal([2, 0, 3, 0], WavSlice.Slice(wav, 2, 4)![^4..]);
        Assert.Null(WavSlice.Slice(wav, 10, null));
        var stereo = wav.ToArray();
        stereo[22] = 2; // Channels: not the layout the cut counts in.
        Assert.Null(WavSlice.Slice(stereo, 0, null));
    }

    // MARK: - Review fixes

    private const string Marker = "[failed]";

    private static readonly MeetingEngineSpan[] ThreeSpans =
    [
        new(Live(DidunyCloud), 0),
        new(AfterStop(Parakeet), 4),
        new(Live(ElevenLabs), 8),
    ];

    [Fact]
    public async Task A_part_that_fails_becomes_a_marker_the_parts_with_text_are_kept()
    {
        var texts = await DictationSwitchPlan.CollectAsync(
            ThreeSpans,
            new Dictionary<int, SpanText> { [0] = new("one", false), [2] = new("three", false) },
            [],
            Marker,
            (_, _, _) => throw new HttpRequestException("timed out"),
            TestContext.Current.CancellationToken,
            (_, _, _) => [1]);
        Assert.Equal("one [failed] three", DictationSwitchPlan.Compose(texts.Select(part => part.Text)));
        Assert.True(texts[1].Translated); // The marker is never sent for translation.
    }

    [Fact]
    public async Task A_first_engine_that_never_connected_is_transcribed_from_0_to_the_cut_by_its_own_engine()
    {
        var calls = new List<string>();
        var ranges = new List<(int From, int? To)>();
        var texts = await DictationSwitchPlan.CollectAsync(
            ThreeSpans,
            new Dictionary<int, SpanText> { [0] = new(string.Empty, false), [2] = new("three", false) },
            [],
            Marker,
            (engine, _, _) =>
            {
                calls.Add(engine);
                return Task.FromResult(engine == DidunyCloud ? "one" : "two");
            },
            TestContext.Current.CancellationToken,
            (_, from, to) =>
            {
                ranges.Add((from, to));
                return [(byte)from];
            });
        Assert.Equal([DidunyCloud, Parakeet], calls);
        Assert.Equal((0, (int?)4), ranges[0]);
        Assert.Equal("one two three", DictationSwitchPlan.Compose(texts.Select(part => part.Text)));
    }

    [Fact]
    public async Task Audio_that_cannot_be_ranged_is_never_sent_to_the_cloud_when_a_local_engine_was_used()
    {
        var engines = new List<string>();
        MeetingEngineSpan[] history = [new(AfterStop(Parakeet), 0), new(Live(DidunyCloud), 4)];
        var texts = await DictationSwitchPlan.CollectAsync(
            history,
            new Dictionary<int, SpanText> { [1] = new("two", false) },
            [],
            Marker,
            (engine, _, _) =>
            {
                engines.Add(engine);
                return Task.FromResult("whole");
            },
            TestContext.Current.CancellationToken,
            (_, _, _) => null);
        Assert.Equal([Parakeet], engines);
        Assert.Equal(["whole"], texts.Select(part => part.Text));
        Assert.Equal(Whisper, DictationSwitchPlan.WholeFallbackEngine([Whisper, DidunyCloud], DidunyCloud));
        Assert.Equal(ElevenLabs, DictationSwitchPlan.WholeFallbackEngine([DidunyCloud, ElevenLabs], ElevenLabs));
        Assert.Equal(Parakeet, DictationSwitchPlan.WholeFallbackEngine([Whisper, DidunyCloud], Parakeet));
    }

    [Fact]
    public async Task The_cut_frame_equals_exactly_what_the_old_consumer_received_under_concurrent_delivery()
    {
        var fanOut = new EngineAudioFanOut();
        var old = 0;
        fanOut.SetConsumer(data => Interlocked.Add(ref old, data.Length));
        var feeder = Task.Run(() =>
        {
            for (var i = 0; i < 20000; i++)
            {
                fanOut.Deliver(new byte[320]);
            }
        }, TestContext.Current.CancellationToken);
        await Task.Delay(2, TestContext.Current.CancellationToken);
        var cut = fanOut.SetConsumer(_ => { });
        await feeder;
        Assert.Equal(cut * 2, Volatile.Read(ref old));
    }
}
