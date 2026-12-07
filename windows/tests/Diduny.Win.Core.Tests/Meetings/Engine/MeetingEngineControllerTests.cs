using Diduny.Win.Core.Engines;
using Diduny.Win.Core.Engines.Switch;
using Diduny.Win.Core.Languages;
using Diduny.Win.Core.Meetings;
using Diduny.Win.Core.Meetings.Engine;
using Diduny.Win.Core.Realtime;

namespace Diduny.Win.Core.Tests.Meetings.Engine;

// Port of: MeetingEngineControllerTests (DidunyTests/RunningMeetingPanelTests.swift), 13 of 14. Dropped:
// translateField (the Mac LiveDictationOverlayStore's Translate field; a UI store test, the Windows panel is S2's).
// The gates are TaskCompletionSources without RunContinuationsAsynchronously, so a release runs the controller's
// continuation inline on the test thread: one thread, as on the UI thread.
public sealed class MeetingEngineControllerTests
{
    private static readonly MeetingEngineTarget Cloud = MeetingEngineTarget.Live(MeetingEngineIds.DidunyCloud);
    private static readonly MeetingEngineTarget Whisper = MeetingEngineTarget.Live(MeetingEngineIds.Whisper);
    private static readonly MeetingEngineTarget Parakeet = MeetingEngineTarget.AfterStopOnly(MeetingEngineIds.Parakeet);

    [Fact]
    public async Task A_switch_feeds_only_the_new_engine_after_the_cut_and_the_old_one_finishes()
    {
        var rig = new Rig(Whisper);
        await rig.Controller.BeginInitial();
        rig.Controller.FanOut.Deliver([1]);
        Assert.Equal(1, rig.Sessions[0].Received);
        rig.HoldNext = true;
        rig.Controller.Click(Cloud);
        await Settle();

        // Connecting: the old engine keeps the audio, the cloud gets nothing.
        rig.Controller.FanOut.Deliver([1]);
        Assert.Equal(2, rig.Sessions[0].Received);
        Assert.Equal(0, rig.Sessions[1].Received);
        rig.Sessions[1].ReleaseStart();
        await Settle();
        rig.Controller.FanOut.Deliver([1]);
        Assert.Equal(2, rig.Sessions[0].Received);
        Assert.Equal(1, rig.Sessions[1].Received);
        Assert.Equal(1, rig.Sessions[0].Finished);
        Assert.Equal([0, 100], rig.Controller.Machine.History.Select(s => s.StartFrame));
    }

    [Fact]
    public async Task A_Record_only_cut_stops_all_live_audio()
    {
        var rig = new Rig(Cloud);
        await rig.Controller.BeginInitial();
        rig.Controller.Click(Parakeet);
        await Settle();
        rig.Controller.FanOut.Deliver([1]);
        Assert.Equal(0, rig.Sessions[0].Received);
        Assert.Equal(1, rig.Sessions[0].Finished);
    }

    [Fact]
    public async Task A_late_ready_after_Stop_disconnects_itself_and_never_becomes_current()
    {
        var rig = new Rig(Parakeet) { HoldNext = true };
        rig.Controller.Click(Cloud);
        await Settle();
        var pending = rig.Sessions[0];
        await rig.Controller.ShutdownAsync(finalize: false);
        pending.ReleaseStart();
        await Settle();
        Assert.True(pending.Cancelled >= 1);
        rig.Controller.FanOut.Deliver([1]);
        Assert.Equal(0, pending.Received);
    }

    public enum LateEnd
    {
        Stop,
        Cancel,
        NewerClick,
    }

    [Theory]
    [InlineData(LateEnd.Stop)]
    [InlineData(LateEnd.Cancel)]
    [InlineData(LateEnd.NewerClick)]
    public async Task A_connect_returning_late_closes_what_it_opened(LateEnd end)
    {
        var rig = new Rig(Parakeet) { HoldNext = true };
        rig.Controller.Click(Cloud);
        await Settle();
        var late = rig.Sessions[0];
        switch (end)
        {
            case LateEnd.Stop:
                await rig.Controller.ShutdownAsync(finalize: true);
                break;
            case LateEnd.Cancel:
                await rig.Controller.ShutdownAsync(finalize: false);
                break;
            default:
                rig.Controller.Click(Parakeet);
                await Settle();
                break;
        }

        var before = late.Cancelled;
        late.ReleaseStart();
        await Settle();
        Assert.Equal(before + 1, late.Cancelled); // The session itself disconnects after start returns.
        rig.Controller.FanOut.Deliver([1]);
        Assert.Equal(0, late.Received);
    }

    [Fact]
    public async Task A_pair_commits_at_the_cut_and_a_newer_click_drops_it()
    {
        var pair = new TranslationLanguagePair("en", "pl");
        var committed = new List<TranslationLanguagePair>();
        var rig = new Rig(Cloud, committed.Add);
        await rig.Controller.BeginInitial();
        rig.HoldNext = true;
        rig.Controller.RestartLive(pair);
        await Settle();
        Assert.Empty(committed);
        rig.Controller.Click(Cloud); // Back: cancels.
        await Settle();
        Assert.Null(rig.Controller.PendingPair);
        rig.Controller.RestartLive(pair);
        await Settle();
        rig.Sessions[^1].ReleaseStart();
        await Settle();
        Assert.Equal([pair], committed);
    }

    [Fact]
    public async Task A_meetings_translation_commits_at_the_cut_a_newer_click_drops_it_and_a_failure_keeps_the_old_one()
    {
        var pair = new TranslationLanguagePair("en", "uk");
        var rig = new Rig(Cloud);
        await rig.Controller.BeginInitial();
        rig.HoldNext = true;
        rig.Controller.RestartLive(pair, "translating EN ↔ UK");
        await Settle();
        Assert.Equal(pair, rig.Controller.SessionTranslation); // The new session connects translating.
        Assert.Empty(rig.Translations);
        rig.Controller.Click(Cloud); // Back: cancels.
        await Settle();
        Assert.Null(rig.Controller.SessionTranslation);
        rig.Controller.RestartLive(pair, "translating EN ↔ UK");
        await Settle();
        rig.Sessions[^1].ReleaseStart();
        await Settle();
        Assert.Equal([pair], rig.Translations);
        Assert.Equal(pair, rig.Controller.LiveTranslation);
        Assert.Equal("translating EN ↔ UK", rig.Controller.Machine.Markers[^1].PairLabel);

        rig.HoldNext = false;
        rig.NextError = new HttpRequestException("offline");
        rig.Controller.RestartLive(null, "transcribing");
        await Settle();
        Assert.Equal(pair, rig.Controller.LiveTranslation); // A failed restart keeps translating.
        Assert.Equal([pair], rig.Translations);
    }

    [Fact]
    public async Task A_cut_to_another_engine_turns_translation_off_and_back_on_Cloud_it_starts_without_it()
    {
        var pair = new TranslationLanguagePair("en", "uk");
        var rig = new Rig(Cloud);
        await rig.Controller.BeginInitial();
        rig.Controller.RestartLive(pair, "translating EN ↔ UK");
        await Settle();
        Assert.Equal(pair, rig.Controller.LiveTranslation);
        rig.Controller.Click(Whisper);
        await Settle();
        Assert.Equal([pair, null], rig.Translations);
        rig.Controller.Click(Cloud);
        await Settle();
        Assert.Null(rig.Controller.SessionTranslation);
        Assert.Equal([pair, null], rig.Translations);
    }

    [Fact]
    public async Task A_cancelled_sessions_status_and_text_are_dropped()
    {
        var rig = new Rig(Cloud);
        await rig.Controller.BeginInitial();
        rig.HoldNext = true;
        rig.Controller.Click(Whisper);
        await Settle();
        var pending = rig.Sessions[1];
        rig.Controller.Click(Cloud);
        await Settle();
        var late = RealtimeConnectionStatus.Failed(RealtimeFailureReason.EngineError);
        pending.Callbacks.Status(late);
        pending.Callbacks.Tokens([new CoalescedTranscriptEvent.Tokens([new RealtimeToken("late", true, null, 0, 0)])]);
        pending.ReleaseStart();
        await Settle();
        Assert.DoesNotContain(late, rig.Statuses);
        Assert.Empty(rig.Applied);
        Assert.Single(rig.Controller.Machine.History);
    }

    [Fact]
    public async Task New_text_waits_for_the_old_tail_so_the_tail_lands_above_the_marker()
    {
        var rig = new Rig(Cloud);
        await rig.Controller.BeginInitial();
        rig.HoldNext = true;
        rig.Controller.Click(MeetingEngineTarget.Live(MeetingEngineIds.ElevenLabs));
        await Settle();
        var old = rig.Sessions[0];
        var fresh = rig.Sessions[1];
        old.HoldsFinish = true;
        fresh.ReleaseStart();
        await Settle();
        fresh.Callbacks.Tokens([new CoalescedTranscriptEvent.Tokens([new RealtimeToken("new", true, null, 0, 0)])]);
        old.Callbacks.Tokens([new CoalescedTranscriptEvent.Tokens([new RealtimeToken("old", true, null, 0, 0)])]);
        Assert.Equal(["old"], rig.Applied);
        old.ReleaseFinish();
        await Settle();
        Assert.Equal(["old", "new"], rig.Applied);
    }

    [Fact]
    public async Task A_402_on_reconnect_moves_the_meeting_to_Record_only()
    {
        var rig = new Rig(Cloud);
        await rig.Controller.BeginInitial();
        rig.Sessions[0].Callbacks.Error(RealtimeTranscriptionException.UsageLimit(new RealtimeUsage(5, 5, null, false)));
        Assert.Equal(Parakeet, rig.Controller.Machine.Running);
        Assert.Equal(MeetingPersistentNote.QuotaMoved, rig.Controller.Machine.PersistentNote);
    }

    [Fact]
    public async Task A_connect_that_fails_returns_the_segment_and_never_touches_the_running_engine()
    {
        var rig = new Rig(Whisper);
        await rig.Controller.BeginInitial();
        rig.NextError = RealtimeTranscriptionException.ConnectionFailed("offline");
        rig.Controller.Click(Cloud);
        await Settle();
        Assert.Equal(Whisper, rig.Controller.Machine.Selected);
        Assert.Equal(EngineFailure.NoInternet, rig.Controller.Machine.Failure);
        rig.Controller.FanOut.Deliver([1]);
        Assert.Equal(1, rig.Sessions[0].Received);
    }

    [Fact]
    public void Drop_rules_per_engine_ElevenLabs_reconnects_are_its_rotation()
    {
        Assert.False(MeetingEngineController.DropSignal(RealtimeConnectionStatus.Reconnecting(1), MeetingEngineIds.DidunyCloud));
        Assert.Null(MeetingEngineController.DropSignal(RealtimeConnectionStatus.Reconnecting(1), MeetingEngineIds.ElevenLabs));
        Assert.True(MeetingEngineController.DropSignal(RealtimeConnectionStatus.Failed(RealtimeFailureReason.ProxyError), MeetingEngineIds.ElevenLabs));
        Assert.Null(MeetingEngineController.DropSignal(RealtimeConnectionStatus.Connected, MeetingEngineIds.DidunyCloud));
    }

    [Fact]
    public async Task Stop_snapshots_each_spans_live_text()
    {
        var rig = new Rig(Cloud);
        await rig.Controller.BeginInitial();
        rig.Sessions[0].Callbacks.Tokens([new CoalescedTranscriptEvent.Tokens([new RealtimeToken("hello", true, null, 0, 0)])]);
        await rig.Controller.ShutdownAsync(finalize: true);
        Assert.Equal("hello", rig.Controller.LiveTexts[0]);
    }

    // Mac settle(): lets the controller's continuations run.
    private static async Task Settle()
    {
        for (var i = 0; i < 10; i++)
        {
            await Task.Delay(2, TestContext.Current.CancellationToken);
        }
    }

    internal sealed class FakeSession(MeetingSessionCallbacks callbacks) : IEngineSession
    {
        private readonly TaskCompletionSource startGate = new();
        private readonly TaskCompletionSource finishGate = new();
        private int received;

        public MeetingSessionCallbacks Callbacks { get; } = callbacks;

        public bool HoldsStart { get; init; }

        public Exception? StartError { get; init; }

        public bool HoldsFinish { get; set; }

        public int Finished { get; private set; }

        public int Cancelled { get; private set; }

        public int Received => Volatile.Read(ref received);

        public Action<byte[]> AudioConsumer => _ => Interlocked.Increment(ref received);

        public async Task StartAsync(CancellationToken cancellationToken)
        {
            if (StartError is { } error)
            {
                throw error;
            }

            if (HoldsStart)
            {
                await startGate.Task.ConfigureAwait(false);
            }
        }

        public async Task<bool> FinishAsync(TimeSpan? cap)
        {
            if (HoldsFinish)
            {
                await finishGate.Task.ConfigureAwait(false);
            }

            Finished += 1;
            return true;
        }

        public Task CancelAsync()
        {
            Cancelled += 1;
            return Task.CompletedTask;
        }

        public void ReleaseStart() => startGate.TrySetResult();

        public void ReleaseFinish() => finishGate.TrySetResult();
    }

    private sealed class Rig
    {
        public Rig(MeetingEngineTarget start, Action<TranslationLanguagePair>? commitPair = null)
        {
            Controller = new MeetingEngineController(start, MeetingEngineIds.Parakeet, new MeetingEngineEnvironment
            {
                ReadFrame = () => 100,
                Elapsed = () => 10,
                Turns = () => Turns,
                FinalText = () => string.Concat(Applied),
                Readiness = _ => null,
                MakeSession = (_, callbacks) =>
                {
                    var session = new FakeSession(callbacks) { HoldsStart = HoldNext, StartError = NextError };
                    Sessions.Add(session);
                    return session;
                },
                ApplyTokens = events =>
                {
                    foreach (var tokens in events.OfType<CoalescedTranscriptEvent.Tokens>())
                    {
                        Applied.AddRange(tokens.Items.Select(t => t.Text));
                    }
                },
                ApplyStatus = Statuses.Add,
                CommitPair = commitPair ?? (_ => { }),
                CommitTranslation = Translations.Add,
                Delay = (_, cancellationToken) => Task.Delay(Timeout.Infinite, cancellationToken),
            });
        }

        public MeetingEngineController Controller { get; }

        public List<FakeSession> Sessions { get; } = [];

        public List<RealtimeConnectionStatus> Statuses { get; } = [];

        public List<string> Applied { get; } = [];

        public List<TranslationLanguagePair?> Translations { get; } = [];

        public bool HoldNext { get; set; }

        public Exception? NextError { get; set; }

        public int Turns { get; set; }
    }
}
