using Diduny.Win.Core.Library;
using Diduny.Win.Core.Meetings;
using static Diduny.Win.Core.Meetings.MeetingEngineIds;

namespace Diduny.Win.Core.Tests.Meetings;

// Port of: MeetingStopPlanTests (DidunyTests/MeetingSwitchingTests.swift). Skipped: roundTripIsMixed and
// failedSwitchStaysSingle (they drive MeetingSwitchMachine, P6), stopLineNamesMode (UI text, P6).
// Plus shouldAcceptRealtimeTranscript (AppDelegate+MeetingRecording.swift).
public sealed class MeetingStopPlanTests
{
    private static MeetingEngineSpan Span(MeetingEngineTarget target, int frame = 0, int? failedAt = null) => new(target, frame, failedAt);

    private static MeetingEngineTarget Live(string engine) => MeetingEngineTarget.Live(engine);

    private static MeetingEngineTarget AfterStop(string engine) => MeetingEngineTarget.AfterStopOnly(engine);

    /// <summary>Everything runs, unless listed in <paramref name="missing"/>.</summary>
    private static MeetingStopPlan Plan(
        MeetingEngineSpan[] spans,
        bool accepted = true,
        bool hasText = true,
        string recordOnly = Parakeet,
        string[]? missing = null,
        MeetingStopPlan.AudioInfo? audio = null) =>
        MeetingStopPlan.Plan(
            spans,
            recordOnly,
            engine => missing?.Contains(engine) == true ? MeetingEngineResolution.None : new MeetingEngineResolution(engine),
            accepted,
            hasText,
            audio);

    /// <summary>100 s at 16 frames a second keeps the ranges readable.</summary>
    private static MeetingStopPlan.AudioInfo Audio(Dictionary<int, string> texts, int skipped = 0) => new(texts, 1600, 16, skipped);

    private static MeetingTranscriptPart.AfterStop Range(double start, double end, string engine) =>
        new(new AudioTrimRange { StartSeconds = start, EndSeconds = end }, engine);

    private static MeetingTranscriptPart.LiveText Text(string text) => new(text);

    private static MeetingStopPlan.WholeRecording Whole(string engine, MeetingStopPlan.PlanReason reason) => new(engine, null, reason);

    [Fact]
    public void Local_then_cloud_keeps_the_cloud_text_and_the_cloud_engine_does_only_the_local_stretch() =>
        Assert.Equal(
            new MeetingStopPlan.Parts([Range(0, 10, DidunyCloud), Text("cloud")], DidunyCloud, null),
            Plan([Span(Live(Whisper)), Span(Live(DidunyCloud), 160)], audio: Audio(new() { [0] = "local", [1] = "cloud" })));

    [Fact]
    public void Ending_on_local_keeps_a_cloud_stretch_in_the_middle() =>
        Assert.Equal(
            new MeetingStopPlan.Parts([Range(0, 10, Whisper), Text("cloud"), Range(20, 100, Whisper)], Whisper, null),
            Plan([Span(Live(Whisper)), Span(Live(DidunyCloud), 160), Span(Live(Whisper), 320)], audio: Audio(new() { [1] = "cloud" })));

    [Fact]
    public void A_lost_reconnect_gap_transcribes_only_the_gap() =>
        Assert.Equal(
            new MeetingStopPlan.Parts([Text("a"), Range(10, 20, DidunyCloud), Text("b")], DidunyCloud, null),
            Plan([Span(Live(DidunyCloud)), Span(AfterStop(Parakeet), 160), Span(Live(DidunyCloud), 320)], audio: Audio(new() { [0] = "a", [2] = "b" })));

    [Fact]
    public void A_terminal_failure_keeps_the_text_and_sends_only_the_rest() =>
        Assert.Equal(
            new MeetingStopPlan.Parts([Text("a"), Range(50, 100, DidunyCloud)], DidunyCloud, null),
            Plan([Span(Live(DidunyCloud), failedAt: 800)], audio: Audio(new() { [0] = "a" })));

    [Fact]
    public void Without_cloud_text_or_with_skipped_chunks_the_whole_recording_is_redone()
    {
        MeetingEngineSpan[] spans = [Span(Live(Whisper)), Span(Live(DidunyCloud), 160)];
        Assert.Equal(Whole(DidunyCloud, MeetingStopPlan.PlanReason.Mixed), Plan(spans, audio: Audio(new() { [0] = "local" })));
        Assert.Equal(Whole(DidunyCloud, MeetingStopPlan.PlanReason.Mixed), Plan(spans, audio: Audio(new() { [1] = "cloud" }, skipped: 1)));
    }

    [Fact]
    public void A_single_clean_cloud_span_keeps_its_live_text()
    {
        Assert.Equal(new MeetingStopPlan.KeepLiveText(DidunyCloud), Plan([Span(Live(DidunyCloud))]));
        Assert.Equal(new MeetingStopPlan.KeepLiveText(ElevenLabs), Plan([Span(Live(ElevenLabs))]));
    }

    [Fact]
    public void Local_then_cloud_without_offsets_redoes_all_of_it() =>
        Assert.Equal(Whole(DidunyCloud, MeetingStopPlan.PlanReason.Mixed), Plan([Span(Live(Whisper)), Span(Live(DidunyCloud), 10)]));

    [Fact]
    public void Cloud_then_local_runs_the_local_engine_and_never_uploads()
    {
        MeetingEngineSpan[] spans = [Span(Live(DidunyCloud)), Span(Live(Whisper), 10)];
        Assert.Equal(Whole(Whisper, MeetingStopPlan.PlanReason.Mixed), Plan(spans));
        Assert.Equal(Whole(AppleSpeech, MeetingStopPlan.PlanReason.Mixed), Plan(spans, recordOnly: DidunyCloud, missing: [Whisper, Parakeet]));
        Assert.Equal(new MeetingStopPlan.SaveOnly(), Plan(spans, recordOnly: DidunyCloud, missing: [Whisper, Parakeet, AppleSpeech]));
    }

    [Fact]
    public void A_local_engine_that_cannot_run_after_stop_uses_a_local_record_only_engine() =>
        Assert.Equal(Whole(Whisper, MeetingStopPlan.PlanReason.LiveDraft), Plan([Span(Live(AppleSpeech))], recordOnly: Whisper, missing: [AppleSpeech]));

    [Fact]
    public void Local_then_record_only_runs_its_engine()
    {
        Assert.Equal(Whole(Parakeet, MeetingStopPlan.PlanReason.Mixed), Plan([Span(Live(Whisper)), Span(AfterStop(Parakeet), 10)]));
        Assert.Equal(Whole(DidunyCloud, MeetingStopPlan.PlanReason.Mixed), Plan([Span(Live(Whisper)), Span(AfterStop(DidunyCloud), 10)]));
    }

    [Fact]
    public void Record_only_then_local_lets_local_decide() =>
        Assert.Equal(Whole(Whisper, MeetingStopPlan.PlanReason.Mixed), Plan([Span(AfterStop(DidunyCloud)), Span(Live(Whisper), 10)], recordOnly: DidunyCloud));

    [Fact]
    public void A_failed_cloud_span_is_redone_and_with_nothing_to_run_its_text_stays()
    {
        Assert.Equal(Whole(DidunyCloud, MeetingStopPlan.PlanReason.Mixed), Plan([Span(Live(DidunyCloud), failedAt: 5)]));
        Assert.Equal(new MeetingStopPlan.KeepLiveText(DidunyCloud), Plan([Span(Live(DidunyCloud), failedAt: 5)], missing: [DidunyCloud]));
        Assert.Equal(new MeetingStopPlan.SaveOnly(), Plan([Span(Live(DidunyCloud), failedAt: 5)], hasText: false, missing: [DidunyCloud]));
    }

    [Fact]
    public void Rejected_cloud_text_is_redone_by_the_cloud_engine() =>
        Assert.Equal(Whole(DidunyCloud, MeetingStopPlan.PlanReason.LiveTextRejected), Plan([Span(Live(DidunyCloud))], accepted: false));

    [Fact]
    public void Local_alone_is_a_draft_its_own_engine_redoes()
    {
        Assert.Equal(Whole(Whisper, MeetingStopPlan.PlanReason.LiveDraft), Plan([Span(Live(Whisper))]));
        Assert.Equal(Whole(AppleSpeech, MeetingStopPlan.PlanReason.LiveDraft), Plan([Span(Live(AppleSpeech))]));
    }

    [Fact]
    public void Record_only_runs_its_engine_and_nothing_to_run_saves_only()
    {
        Assert.Equal(Whole(Whisper, MeetingStopPlan.PlanReason.RecordOnly), Plan([Span(AfterStop(Whisper))]));
        Assert.Equal(new MeetingStopPlan.SaveOnly(), Plan([Span(AfterStop(Parakeet))], missing: [Parakeet]));
    }

    [Fact]
    public void Windows_v1_record_only_signed_out_saves_only()
    {
        Assert.Equal(new MeetingStopPlan.SaveOnly(), Plan([Span(AfterStop(DidunyCloud))], recordOnly: DidunyCloud, missing: [DidunyCloud]));
        Assert.Equal(new MeetingStopPlan.SaveOnly(), Plan([]));
    }

    // MARK: - shouldAcceptRealtimeTranscript

    [Theory]
    [InlineData("", 10, true, false)]
    [InlineData("   ", 10, true, false)]
    [InlineData("hi", 600, true, true)]
    [InlineData("hi", 29.9, false, true)]
    [InlineData("hi", 30, false, false)]
    public void Accepts_live_text_by_finalization_and_duration(string text, double duration, bool finished, bool expected) =>
        Assert.Equal(expected, MeetingStopPlan.ShouldAcceptRealtimeTranscript(text, duration, finished));

    [Fact]
    public void A_long_unfinished_meeting_needs_at_least_120_characters()
    {
        Assert.False(MeetingStopPlan.ShouldAcceptRealtimeTranscript(new string('a', 119) + "   ", 600, false));
        Assert.True(MeetingStopPlan.ShouldAcceptRealtimeTranscript(new string('a', 120), 600, false));
    }
}
