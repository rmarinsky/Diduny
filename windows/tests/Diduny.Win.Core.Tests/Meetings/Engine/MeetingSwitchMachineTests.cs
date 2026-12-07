using Diduny.Win.Core.Engines;
using Diduny.Win.Core.Engines.Switch;
using Diduny.Win.Core.Meetings;
using Diduny.Win.Core.Meetings.Engine;

namespace Diduny.Win.Core.Tests.Meetings.Engine;

// Port of: MeetingSwitchMachineTests (DidunyTests/MeetingSwitchingTests.swift), 24 tests. ADR-0013 D8: the switching
// rules, without audio, sockets or a clock. Windows: Apple Speech is dropped, so the "other live target" of
// clickDuringConnecting is ElevenLabs; SwitchFailure.noModel carries no engine (EngineFailure.NoModel).
public sealed class MeetingSwitchMachineTests
{
    private static readonly MeetingEngineTarget Cloud = MeetingEngineTarget.Live(MeetingEngineIds.DidunyCloud);
    private static readonly MeetingEngineTarget Local = MeetingEngineTarget.Live(MeetingEngineIds.Whisper);
    private static readonly MeetingEngineTarget Record = MeetingEngineTarget.AfterStopOnly(MeetingEngineIds.Parakeet);
    private static readonly MeetingEngineTarget ElevenLabs = MeetingEngineTarget.Live(MeetingEngineIds.ElevenLabs);

    private static MeetingSwitchMachine Machine(MeetingEngineTarget? start = null) => new(start ?? Cloud, MeetingEngineIds.Parakeet);

    private static MeetingCutPoint At(double elapsed, int turns = 1) => new((int)(elapsed * 16000), elapsed, turns);

    private static SwitchEvent.Click Click(MeetingEngineTarget target, double elapsed, EngineFailure? failure = null, int turns = 1) =>
        new SwitchEvent.Click(target, failure, At(elapsed, turns));

    [Fact]
    public void A_live_click_highlights_at_once_connects_and_cuts_only_when_ready()
    {
        var m = Machine(Local);
        Assert.Equal([new SwitchEffect.StartSession(2, Cloud)], m.Handle(Click(Cloud, 6)));
        Assert.Equal(Cloud, m.Selected);
        Assert.Equal(Local, m.Running);
        Assert.True(m.IsConnecting);
        Assert.Single(m.History);
        Assert.Equal([new SwitchEffect.CutTo(2)], m.Handle(new SwitchEvent.SessionReady(2, At(8))));
        Assert.Equal(Cloud, m.Running);
        Assert.False(m.IsConnecting);
        Assert.Equal([0, 8 * 16000], m.History.Select(s => s.StartFrame));
    }

    [Fact]
    public void Record_only_cuts_now_and_stops_the_current_engine()
    {
        var m = Machine();
        Assert.Equal([new SwitchEffect.StopCurrent()], m.Handle(Click(Record, 10)));
        Assert.Equal(Record, m.Running);
        Assert.Null(m.RunningId);
        Assert.Equal(2, m.History.Count);
    }

    [Theory]
    [InlineData(EngineFailure.NoInternet)]
    [InlineData(EngineFailure.NoModel)]
    [InlineData(EngineFailure.NoQuota)]
    [InlineData(EngineFailure.SignedOut)]
    [InlineData(EngineFailure.NeedsKey)]
    [InlineData(EngineFailure.TimedOut)]
    [InlineData(EngineFailure.Other)]
    public void Every_failure_returns_to_the_previous_target_and_records_nothing(EngineFailure reason)
    {
        var m = Machine();
        m.Handle(Click(Local, 5));
        Assert.Empty(m.Handle(new SwitchEvent.SessionFailed(2, reason)));
        Assert.Equal(Cloud, m.Selected);
        Assert.Equal(Cloud, m.Running);
        Assert.Equal(reason, m.Failure);
        Assert.Single(m.History);
        Assert.Empty(m.Markers);
    }

    [Fact]
    public void A_failed_pre_check_connects_nothing()
    {
        var m = Machine();
        Assert.Empty(m.Handle(Click(Local, 5, EngineFailure.NoModel)));
        Assert.Equal(Cloud, m.Selected);
        Assert.Equal(EngineFailure.NoModel, m.Failure);
    }

    [Fact]
    public void A_click_during_connecting_cancels_and_a_new_live_target_starts_a_new_session()
    {
        var m = Machine();
        m.Handle(Click(Local, 5));
        Assert.Equal([new SwitchEffect.CancelSession(2), new SwitchEffect.StartSession(3, ElevenLabs)], m.Handle(Click(ElevenLabs, 6)));
        Assert.Equal([new SwitchEffect.CancelSession(3)], m.Handle(Click(Cloud, 7)));
        Assert.Equal(Cloud, m.Selected);
        Assert.False(m.IsConnecting);
        Assert.Single(m.History);
        Assert.Empty(m.Markers);
    }

    [Fact]
    public void Record_only_during_connecting_cancels_and_cuts_now()
    {
        var m = Machine();
        m.Handle(Click(Local, 5));
        Assert.Equal([new SwitchEffect.CancelSession(2), new SwitchEffect.StopCurrent()], m.Handle(Click(Record, 6)));
        Assert.Equal(Record, m.Running);
    }

    [Fact]
    public void A_stale_sessions_ready_or_failure_is_ignored()
    {
        var m = Machine();
        m.Handle(Click(Local, 5));
        m.Handle(Click(Cloud, 6));
        Assert.Empty(m.Handle(new SwitchEvent.SessionReady(2, At(7))));
        Assert.Empty(m.Handle(new SwitchEvent.SessionFailed(2, EngineFailure.Other)));
        Assert.Equal(Cloud, m.Running);
        Assert.Null(m.Failure);
    }

    [Fact]
    public void End_during_connecting_cancels_and_nothing_fires_after_it()
    {
        var m = Machine();
        m.Handle(Click(Local, 5));
        Assert.Equal([new SwitchEffect.CancelSession(2)], m.Handle(new SwitchEvent.End()));
        Assert.Empty(m.Handle(new SwitchEvent.SessionReady(2, At(6))));
        Assert.Empty(m.Handle(Click(Record, 7)));
        Assert.Empty(m.Handle(new SwitchEvent.QuotaExhausted(At(8))));
        Assert.Single(m.History);
    }

    [Fact]
    public void Quota_cuts_Diduny_to_Record_only_with_a_persistent_line()
    {
        var m = Machine();
        Assert.Equal([new SwitchEffect.StopCurrent()], m.Handle(new SwitchEvent.QuotaExhausted(At(30))));
        Assert.Equal(MeetingEngineTarget.AfterStopOnly(MeetingEngineIds.Parakeet), m.Running);
        Assert.Equal(MeetingPersistentNote.QuotaMoved, m.PersistentNote);
    }

    [Fact]
    public void Quota_while_Diduny_is_still_connecting_cancels_it_and_returns()
    {
        var m = Machine(Local);
        m.Handle(Click(Cloud, 5));
        Assert.Equal([new SwitchEffect.CancelSession(2)], m.Handle(new SwitchEvent.QuotaExhausted(At(6))));
        Assert.Equal(Local, m.Running);
        Assert.Equal(Local, m.Selected);
    }

    [Fact]
    public void Changing_the_Record_only_engine_on_Record_only_starts_nothing_and_adds_no_line()
    {
        var m = Machine(Record);
        Assert.Empty(m.Handle(Click(MeetingEngineTarget.AfterStopOnly(MeetingEngineIds.Whisper), 4)));
        Assert.Equal(MeetingEngineIds.Whisper, m.AfterStopEngine);
        Assert.Empty(m.Markers);
        Assert.Single(m.History);
    }

    [Fact]
    public void A_recovered_drop_changes_nothing_a_terminal_one_marks_the_span_a_stale_one_does_not()
    {
        var m = Machine();
        m.Handle(new SwitchEvent.Dropped(1, false, 1));
        m.Handle(new SwitchEvent.Dropped(9, true, 1));
        Assert.Equal([new MeetingEngineSpan(Cloud, 0)], m.History);
        m.Handle(new SwitchEvent.Dropped(1, true, 500));
        Assert.Equal(500, m.History[0].FailedAtFrame);
        Assert.Equal(MeetingPersistentNote.Offline, m.PersistentNote);
    }

    [Fact]
    public void Audio_a_reconnect_lost_becomes_its_own_after_Stop_span_and_the_live_engine_goes_on_after_it()
    {
        var m = Machine();
        m.Handle(new SwitchEvent.AudioLost(9, 100, 200));
        Assert.Single(m.History);
        m.Handle(new SwitchEvent.AudioLost(1, 100, 200));
        Assert.Equal([Cloud, MeetingEngineTarget.AfterStopOnly(MeetingEngineIds.Parakeet), Cloud], m.History.Select(s => s.Target));
        Assert.Equal([0, 100, 200], m.History.Select(s => s.StartFrame));
        Assert.Equal(Cloud, m.Running);
    }

    [Fact]
    public void A_reconnect_that_never_came_back_leaves_the_rest_of_the_span_without_live_text()
    {
        var m = Machine();
        m.Handle(new SwitchEvent.AudioLost(1, 300, null));
        Assert.Single(m.History);
        Assert.Equal(300, m.History[0].FailedAtFrame);
    }

    [Fact]
    public void Only_audio_past_the_15_s_buffer_is_lost()
    {
        Assert.Null(MeetingEngineController.LostAudio(1000, 1000 + 240_000));
        Assert.Equal((1000, 161_000), MeetingEngineController.LostAudio(1000, 1000 + 400_000));
    }

    // MARK: - Markers

    [Fact]
    public void A_marker_carries_its_time_and_its_position()
    {
        var m = Machine(Local);
        m.Handle(Click(Cloud, 380, turns: 2));
        m.Handle(new SwitchEvent.SessionReady(2, At(382, turns: 2)));
        m.Handle(new SwitchEvent.TailFinished(3));
        Assert.Single(m.Markers);
        Assert.Equal(382, m.Markers[0].Elapsed);
        Assert.Equal(3, m.Markers[0].AfterTurnCount);
    }

    [Fact]
    public void Live_to_live_with_no_words_leaves_one_line_the_latest()
    {
        var m = Machine(Local);
        m.Handle(Click(Cloud, 10));
        m.Handle(new SwitchEvent.SessionReady(2, At(11)));
        m.Handle(Click(ElevenLabs, 20));
        m.Handle(new SwitchEvent.SessionReady(3, At(21)));
        var marker = Assert.Single(m.Markers);
        Assert.Equal(Local, marker.From);
        Assert.Equal(ElevenLabs, marker.To);
        Assert.Equal(21, marker.Elapsed);
    }

    [Fact]
    public void Words_between_two_switches_keep_both_lines()
    {
        var m = Machine(Local);
        m.Handle(Click(Cloud, 10));
        m.Handle(new SwitchEvent.SessionReady(2, At(11)));
        m.Handle(new SwitchEvent.WordsArrived());
        m.Handle(Click(ElevenLabs, 20));
        m.Handle(new SwitchEvent.SessionReady(3, At(21)));
        Assert.Equal(2, m.Markers.Count);
    }

    [Theory]
    [InlineData(2.9, 0, 3)]
    [InlineData(3.1, 2, 3)]
    public void A_round_trip_inside_3_s_leaves_no_line_but_stays_in_the_history(double delay, int lines, int spans)
    {
        var m = Machine();
        m.Handle(Click(Record, 100));
        m.Handle(Click(Cloud, 100 + delay));
        m.Handle(new SwitchEvent.SessionReady(2, At(100 + delay)));
        Assert.Equal(lines, m.Markers.Count);
        Assert.Equal(spans, m.History.Count);
    }

    [Fact]
    public void Record_only_opens_a_gap_and_the_way_back_closes_it()
    {
        var m = Machine();
        m.Handle(Click(Record, 100));
        Assert.Equal(100, m.Markers[^1].GapStart);
        Assert.Null(m.Markers[^1].GapEnd);
        m.Handle(Click(Cloud, 140));
        m.Handle(new SwitchEvent.SessionReady(2, At(143)));
        Assert.Equal(143, m.Markers[0].GapEnd);
        Assert.Equal(2, m.Markers.Count);
    }

    [Fact]
    public void Record_only_with_no_text_yet_shows_no_line()
    {
        var m = Machine();
        m.Handle(Click(Record, 10, turns: 0));
        Assert.Empty(m.Markers);
    }

    [Fact]
    public void Clicking_the_running_engine_retries_only_after_a_terminal_failure()
    {
        var m = Machine();
        Assert.Empty(m.Handle(Click(Cloud, 5)));
        m.Handle(new SwitchEvent.Dropped(1, true, 10));
        Assert.Equal([new SwitchEffect.StartSession(2, Cloud)], m.Handle(Click(Cloud, 6)));
    }

    [Fact]
    public void A_pre_check_failure_keeps_what_to_retry()
    {
        var m = Machine();
        m.Handle(Click(Local, 5, EngineFailure.Other));
        Assert.Equal(Local, m.FailedTarget);
        var line = MeetingSwitchText.Line(m, translateMeeting: false)!;
        Assert.Equal(MeetingEngineKeys.SwitchFailed, line.Key);
        Assert.Equal(MeetingLineAction.TryAgain, line.Action);

        // Mac display.failedTarget = nil (the Windows line reads the machine): a new click clears both, so no link.
        m.Handle(Click(Record, 6));
        Assert.Null(m.FailedTarget);
        Assert.Null(MeetingSwitchText.Line(m, translateMeeting: false));
    }

    [Fact]
    public void A_pair_change_is_a_live_to_live_cut_with_its_own_line_and_keeps_the_engine()
    {
        var m = Machine();
        Assert.Equal([new SwitchEffect.StartSession(2, Cloud)], m.Handle(new SwitchEvent.RestartLive("EN ↔ PL", null)));
        m.Handle(new SwitchEvent.SessionReady(2, At(60)));
        Assert.Equal("EN ↔ PL", m.Markers[0].PairLabel);
        Assert.Equal(2, m.History.Count);
    }
}
