using Diduny.Win.Core.Library;
using Diduny.Win.Core.Meetings;
using Diduny.Win.Core.Meetings.Translation;

namespace Diduny.Win.Core.Tests.Meetings.Translation;

// Port of: TranslatePlanTests (DidunyTests/MeetingSwitchingTests.swift), all 5. Sample rate 16, total 1600 frames
// (100 s), after-Stop engine Parakeet, as the Swift helper.
public sealed class TranslatePlanTests
{
    private static IReadOnlyList<MeetingTranscriptPart> Plan(IReadOnlyList<MeetingEngineSpan> spans, Dictionary<int, string> texts, int total = 1600, int skipped = 0) =>
        TranslatePlan.Plan(spans, texts, MeetingEngineIds.Parakeet, total, 16, skipped);

    private static MeetingTranscriptPart.AfterStop Audio(double start, double end, string engine) =>
        new(new AudioTrimRange { StartSeconds = start, EndSeconds = end }, engine);

    [Fact]
    public void Live_then_after_Stop_the_text_then_only_the_rest_of_the_audio()
    {
        var spans = new[]
        {
            new MeetingEngineSpan(MeetingEngineTarget.Live(MeetingEngineIds.DidunyCloud), 0),
            new MeetingEngineSpan(MeetingEngineTarget.AfterStopOnly(MeetingEngineIds.Parakeet), 160),
        };
        Assert.Equal<MeetingTranscriptPart>(
            [new MeetingTranscriptPart.LiveText("hi"), Audio(10, 100, MeetingEngineIds.Parakeet)],
            Plan(spans, new() { [0] = "hi" }));
    }

    [Fact]
    public void Several_cuts_stay_in_time_order()
    {
        var spans = new[]
        {
            new MeetingEngineSpan(MeetingEngineTarget.AfterStopOnly(MeetingEngineIds.Whisper), 0),
            new MeetingEngineSpan(MeetingEngineTarget.Live(MeetingEngineIds.DidunyCloud), 160),
            new MeetingEngineSpan(MeetingEngineTarget.Live(MeetingEngineIds.DidunyCloud), 320),
            new MeetingEngineSpan(MeetingEngineTarget.AfterStopOnly(MeetingEngineIds.Parakeet), 480),
        };
        Assert.Equal<MeetingTranscriptPart>(
            [
                Audio(0, 10, MeetingEngineIds.Whisper),
                new MeetingTranscriptPart.LiveText("a"),
                new MeetingTranscriptPart.LiveText("b"),
                Audio(30, 100, MeetingEngineIds.Parakeet),
            ],
            Plan(spans, new() { [1] = "a", [2] = "b" }));
    }

    [Fact]
    public void A_terminal_failure_turns_the_rest_of_its_span_into_audio_on_the_Record_only_engine()
    {
        var spans = new[] { new MeetingEngineSpan(MeetingEngineTarget.Live(MeetingEngineIds.DidunyCloud), 0, FailedAtFrame: 800) };
        Assert.Equal<MeetingTranscriptPart>(
            [new MeetingTranscriptPart.LiveText("a"), Audio(50, 100, MeetingEngineIds.Parakeet)],
            Plan(spans, new() { [0] = "a" }));
    }

    [Fact]
    public void Skipped_chunks_make_offsets_unusable_no_parts_so_one_whole_translation()
    {
        Assert.Empty(Plan([new MeetingEngineSpan(MeetingEngineTarget.Live(MeetingEngineIds.DidunyCloud), 0)], new() { [0] = "a" }, skipped: 1));
    }

    [Fact]
    public void A_zero_length_span_is_dropped()
    {
        var spans = new[]
        {
            new MeetingEngineSpan(MeetingEngineTarget.AfterStopOnly(MeetingEngineIds.Whisper), 0),
            new MeetingEngineSpan(MeetingEngineTarget.Live(MeetingEngineIds.DidunyCloud), 0),
        };
        Assert.Equal<MeetingTranscriptPart>([new MeetingTranscriptPart.LiveText("a")], Plan(spans, new() { [1] = "a" }));
    }
}
