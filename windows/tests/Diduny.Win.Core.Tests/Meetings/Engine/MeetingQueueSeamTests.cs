using Diduny.Win.Core.Audio;
using Diduny.Win.Core.Dictation;
using Diduny.Win.Core.Engines;
using Diduny.Win.Core.Engines.Switch;
using Diduny.Win.Core.Library;
using Diduny.Win.Core.Meetings;
using Diduny.Win.Core.Meetings.Engine;
using Diduny.Win.Core.Net;
using Diduny.Win.Core.Processing;
using Diduny.Win.Core.Tests.Library;


namespace Diduny.Win.Core.Tests.Meetings.Engine;

// Port of: MeetingQueueSeamTests (DidunyTests/MeetingSwitchingTests.swift), 8 of 11, plus the Windows journal, lane
// and FLAC checks. Dropped to S2 (meeting translation owns enqueueTranslateMeetingAfterStop): translatePickRuns,
// translateNoEngine. Not ported: realReadiness's Apple Speech base source (the readiness half is
// Mid_meeting_readiness_reaches_saveOnly below).
public sealed class MeetingQueueSeamTests : LibraryTestBase
{
    private readonly RecordingsLibrary library;
    private readonly List<string> engines = [];
    private readonly List<bool> diarize = [];

    public MeetingQueueSeamTests()
    {
        library = new RecordingsLibrary(Paths, Options());
    }

    private Func<string, bool, IReadOnlyList<string>, CancellationToken, Task<MeetingRunTranscript>> Cloud { get; set; } = null!;

    private Func<string, string?, string, CancellationToken, Task<MeetingRunTranscript>> Batch { get; set; } = null!;

    private MeetingQueueEngineRunner Runner()
    {
        Cloud ??= (_, diarizeIt, _, _) =>
        {
            lock (engines)
            {
                engines.Add("cloud");
                diarize.Add(diarizeIt);
            }

            return Task.FromResult(MeetingRunTranscript.Of("cloud text"));
        };
        Batch ??= (engine, _, _, _) =>
        {
            lock (engines)
            {
                engines.Add(engine);
            }

            return Task.FromResult(MeetingRunTranscript.Of(engine == MeetingEngineIds.Whisper ? "whisper text" : "device text"));
        };
        return new MeetingQueueEngineRunner(
            (path, d, h, ct) => Cloud(path, d, h, ct),
            (engine, model, path, ct) => Batch(engine, model, path, ct),
            (text, target, _) => Task.FromResult($"{text} [{target}]"));
    }

    private MeetingTranscriptionQueue Queue(bool session = true, QueueJournal? journal = null) => new(new MeetingQueueDependencies
    {
        Library = library,
        Runner = Runner(),
        HasSession = () => session,
        LocalModelIsAvailable = _ => true,
        Journal = journal,
        WorkDirectory = Path.Combine(Root, "work"),
    });

    private async Task<Guid> MeetingAsync(double seconds = 10)
    {
        await library.LoadAsync(TestContext.Current.CancellationToken);
        var wav = WavSlice.WavFile(new short[(int)(seconds * 16000)]);
        return (await library.AddAsync(wav, new NewRecording { Type = RecordingType.Meeting, DurationSeconds = seconds }, forceSave: true))!.Value;
    }

    private Recording Saved(Guid id) => library.Items.Single(r => r.Id == id);

    private static async Task UntilIdleAsync(MeetingTranscriptionQueue queue)
    {
        for (var i = 0; i < 400 && !queue.IsIdle; i++)
        {
            await Task.Delay(10, TestContext.Current.CancellationToken);
        }

        Assert.True(queue.IsIdle);
    }

    [Theory]
    [InlineData(MeetingEngineIds.DidunyCloud, "cloud")]
    [InlineData(MeetingEngineIds.ElevenLabs, MeetingEngineIds.ElevenLabs)]
    [InlineData(MeetingEngineIds.Whisper, MeetingEngineIds.Whisper)]
    [InlineData(MeetingEngineIds.Parakeet, MeetingEngineIds.Parakeet)]
    public async Task The_runner_sends_each_engine_to_itself(string engine, string expected)
    {
        await Runner().TranscribeAsync(engine, null, "audio.wav", diarize: true, [], TestContext.Current.CancellationToken);
        Assert.Equal([expected], engines);
    }

    [Fact]
    public async Task C22_signed_out_a_named_Whisper_transcribes_through_the_runner()
    {
        var id = await MeetingAsync();
        var queue = Queue(session: false);
        Assert.True(queue.Enqueue(id, new MeetingQueueRequest(MeetingQueueAction.TranscribeDiarize) { EngineOverride = MeetingEngineIds.Whisper }));
        await UntilIdleAsync(queue);
        Assert.Equal([MeetingEngineIds.Whisper], engines);
        Assert.Equal(ProcessingStatus.Transcribed, Saved(id).Status);
    }

    [Fact]
    public async Task Signed_out_a_named_Diduny_Cloud_still_refuses()
    {
        var id = await MeetingAsync();
        var queue = Queue(session: false);
        Assert.False(queue.Enqueue(id, new MeetingQueueRequest(MeetingQueueAction.TranscribeDiarize) { EngineOverride = MeetingEngineIds.DidunyCloud }));
        for (var i = 0; i < 100 && Saved(id).Status != ProcessingStatus.Failed; i++)
        {
            await Task.Delay(10, TestContext.Current.CancellationToken);
        }

        Assert.Equal(ProcessingStatus.Failed, Saved(id).Status);
    }

    [Fact]
    public async Task C16_Diduny_out_of_quota_retries_on_this_PC()
    {
        var id = await MeetingAsync();
        Cloud = (_, _, _, _) => throw new UsageLimitExceededException(5, 5);
        var queue = Queue();
        Assert.True(queue.Enqueue(id, new MeetingQueueRequest(MeetingQueueAction.TranscribeDiarize)
        {
            EngineOverride = MeetingEngineIds.DidunyCloud,
            LocalFallbackOnUsageLimit = true,
        }));
        await UntilIdleAsync(queue);
        Assert.Equal([MeetingEngineIds.Whisper], engines);
        Assert.Equal(ProcessingStatus.Transcribed, Saved(id).Status);
    }

    [Fact]
    public async Task A_failed_redo_saves_the_meetings_live_text_and_keeps_the_audio()
    {
        var id = await MeetingAsync();
        Batch = (_, _, _, _) => throw new InvalidOperationException("boom");
        var queue = Queue();
        Assert.True(queue.Enqueue(id, new MeetingQueueRequest(MeetingQueueAction.TranscribeDiarize)
        {
            EngineOverride = MeetingEngineIds.Whisper,
            TextIfItFails = "live words",
        }));
        await UntilIdleAsync(queue);
        var saved = Saved(id);
        Assert.Equal(ProcessingStatus.Failed, saved.Status);
        Assert.Equal("live words", saved.TranscriptionText);
        Assert.True(File.Exists(library.AudioPath(saved)));
    }

    [Fact]
    public void Mid_meeting_readiness_reaches_saveOnly_when_nothing_can_run()
    {
        Assert.Equal(EngineFailure.SignedOut, MeetingEngineController.Failure(new EngineReadiness(EngineReadinessState.SignedOut), MeetingEngineIds.DidunyCloud));
        Assert.Equal(EngineFailure.NoQuota, MeetingEngineController.Failure(new EngineReadiness(EngineReadinessState.NoQuota), MeetingEngineIds.DidunyCloud));
        Assert.Equal(EngineFailure.NoModel, MeetingEngineController.Failure(new EngineReadiness(EngineReadinessState.NotDownloaded), MeetingEngineIds.Whisper));
        Assert.IsType<MeetingStopPlan.SaveOnly>(MeetingStopPlan.Plan(
            [new MeetingEngineSpan(MeetingEngineTarget.AfterStopOnly(MeetingEngineIds.Whisper), 0)],
            MeetingEngineIds.Whisper,
            _ => MeetingEngineResolution.None,
            liveTextAccepted: false));
    }

    [Fact]
    public async Task Parts_keep_live_text_translate_only_the_ranges_and_save_as_translated()
    {
        var id = await MeetingAsync();
        var queue = Queue();
        Assert.True(queue.Enqueue(id, new MeetingQueueRequest(MeetingQueueAction.TranslateParts)
        {
            TargetLanguage = "uk",
            Parts = [new MeetingTranscriptPart.LiveText("kept"), new MeetingTranscriptPart.AfterStop(null, MeetingEngineIds.Parakeet)],
        }));
        await UntilIdleAsync(queue);
        var saved = Saved(id);
        Assert.Equal(ProcessingStatus.Translated, saved.Status);
        Assert.Contains("kept", saved.TranscriptionText, StringComparison.Ordinal);
        Assert.Contains("device text [uk]", saved.TranscriptionText, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Transcribe_parts_keep_the_cloud_text_diarize_only_the_ranges_and_save_as_transcribed()
    {
        var id = await MeetingAsync();
        var queue = Queue();
        Assert.True(queue.Enqueue(id, new MeetingQueueRequest(MeetingQueueAction.TranscribeParts)
        {
            Parts = [new MeetingTranscriptPart.LiveText("kept"), new MeetingTranscriptPart.AfterStop(null, MeetingEngineIds.DidunyCloud)],
        }));
        await UntilIdleAsync(queue);
        var saved = Saved(id);
        Assert.Equal(ProcessingStatus.Transcribed, saved.Status);
        Assert.Contains("kept", saved.TranscriptionText, StringComparison.Ordinal);
        Assert.Contains("cloud text", saved.TranscriptionText, StringComparison.Ordinal);
        Assert.Equal(["cloud"], engines);
        Assert.Equal([true], diarize);
    }

    [Fact]
    public async Task A_failed_part_keeps_what_is_ready_and_the_first_error()
    {
        var (text, error) = await MeetingQueueEngineRunner.ComposePartsAsync(
            [new MeetingTranscriptPart.LiveText("kept"), new MeetingTranscriptPart.AfterStop(null, MeetingEngineIds.Parakeet), new MeetingTranscriptPart.LiveText("later")],
            (_, _) => throw new InvalidOperationException("boom"));
        Assert.Equal("kept\n\nlater", text);
        Assert.IsType<InvalidOperationException>(error);

        // Windows (spec 10 §10.1): the queue puts "[part not transcribed]" where the part was.
        var (marked, _) = await MeetingQueueEngineRunner.ComposePartsAsync(
            [new MeetingTranscriptPart.LiveText("kept"), new MeetingTranscriptPart.AfterStop(null, MeetingEngineIds.Parakeet)],
            (_, _) => throw new InvalidOperationException("boom"),
            "[part not transcribed]");
        Assert.Equal("kept\n\n[part not transcribed]", marked);
    }

    // MARK: - Windows

    [Fact]
    public async Task Cloud_5_s_Local_5_s_parts_slice_the_audio_in_time_order()
    {
        var id = await MeetingAsync(10);
        var lengths = new List<long>();
        Batch = (engine, _, path, _) =>
        {
            lengths.Add(new FileInfo(path).Length);
            return Task.FromResult(MeetingRunTranscript.Of("local half"));
        };
        var queue = Queue();
        Assert.True(queue.Enqueue(id, new MeetingQueueRequest(MeetingQueueAction.TranscribeParts)
        {
            EngineOverride = MeetingEngineIds.Whisper,
            Parts =
            [
                new MeetingTranscriptPart.LiveText("cloud half"),
                new MeetingTranscriptPart.AfterStop(new AudioTrimRange { StartSeconds = 5, EndSeconds = 10 }, MeetingEngineIds.Whisper),
            ],
        }));
        await UntilIdleAsync(queue);
        Assert.Equal("cloud half\n\nlocal half", Saved(id).TranscriptionText);
        Assert.Equal([44 + (5 * 16000 * 2)], lengths);
    }

    [Fact]
    public async Task The_journal_holds_whole_file_jobs_but_never_parts()
    {
        var first = await MeetingAsync();
        var second = await MeetingAsync();
        var hold = new TaskCompletionSource();
        Batch = async (_, _, _, _) =>
        {
            await hold.Task;
            return MeetingRunTranscript.Of("text");
        };
        var journal = new QueueJournal(Path.Combine(Root, "processing_queue.json"));
        var queue = Queue(journal: journal);
        Assert.True(queue.Enqueue(first, new MeetingQueueRequest(MeetingQueueAction.Transcribe) { EngineOverride = MeetingEngineIds.Whisper, SpeakerLabels = false }));
        Assert.True(queue.Enqueue(second, new MeetingQueueRequest(MeetingQueueAction.TranscribeParts)
        {
            Parts = [new MeetingTranscriptPart.AfterStop(null, MeetingEngineIds.Whisper)],
        }));

        var entry = Assert.Single(journal.Load());
        Assert.Equal(first, entry.RecordingId);
        Assert.Equal(QueueJournalEntry.QueueAction.Transcribe, entry.Action);
        Assert.Equal(MeetingEngineIds.Whisper, entry.EngineOverride);
        Assert.False(entry.SpeakerLabels);

        hold.SetResult();
        await UntilIdleAsync(queue);
        Assert.Empty(journal.Load());
    }

    [Fact]
    public void Engines_on_this_PC_take_one_at_a_time_the_cloud_three()
    {
        var local = new MeetingQueueRequest(MeetingQueueAction.Transcribe) { EngineOverride = MeetingEngineIds.Whisper };
        var cloud = new MeetingQueueRequest(MeetingQueueAction.TranscribeDiarize);
        var parts = new MeetingQueueRequest(MeetingQueueAction.TranscribeParts) { EngineOverride = MeetingEngineIds.DidunyCloud };
        Assert.Equal(WorkLane.OnThisPc, MeetingTranscriptionQueue.LaneFor(local));
        Assert.Equal(WorkLane.Cloud, MeetingTranscriptionQueue.LaneFor(cloud));
        Assert.Equal(WorkLane.OnThisPc, MeetingTranscriptionQueue.LaneFor(parts));
        Assert.False(ProcessingBoard.LaneHasRoom(WorkLane.OnThisPc, [WorkLane.OnThisPc]));
        Assert.True(ProcessingBoard.LaneHasRoom(WorkLane.Cloud, [WorkLane.Cloud, WorkLane.Cloud, WorkLane.OnThisPc]));
        Assert.False(ProcessingBoard.LaneHasRoom(WorkLane.Cloud, [WorkLane.Cloud, WorkLane.Cloud, WorkLane.Cloud]));
    }

    [Fact]
    public void A_FlacWriter_file_reads_back_sample_for_sample()
    {
        var samples = Enumerable.Range(0, 16000 * 3 + 123)
            .Select(i => (short)(i % 4000 < 100 ? 0 : 8000 * Math.Sin(i * 2 * Math.PI * 440 / 16000) + (i % 7 * 300)))
            .ToArray();
        var wavPath = Path.Combine(Root, "in.wav");
        var flacPath = Path.Combine(Root, "in.flac");
        File.WriteAllBytes(wavPath, WavSlice.WavFile(samples));
        FlacWriter.EncodeWav(wavPath, flacPath);
        Assert.Equal(samples, MeetingFlacReader.DecodeMono(File.ReadAllBytes(flacPath)));
        Assert.Equal(File.ReadAllBytes(wavPath), MeetingFlacReader.ReadAsWav(flacPath));
    }

    [Fact]
    public void The_queue_request_of_each_plan()
    {
        Assert.Null(MeetingController.AfterStopRequest(new MeetingStopPlan.SaveOnly(), null));
        var whole = MeetingController.AfterStopRequest(new MeetingStopPlan.WholeRecording(MeetingEngineIds.DidunyCloud, null, MeetingStopPlan.PlanReason.LiveTextRejected), "live")!;
        Assert.Equal(MeetingQueueAction.TranscribeDiarize, whole.Action);
        Assert.True(whole.LocalFallbackOnUsageLimit);
        Assert.Equal("live", whole.TextIfItFails);
        var local = MeetingController.AfterStopRequest(new MeetingStopPlan.WholeRecording(MeetingEngineIds.Whisper, "base", MeetingStopPlan.PlanReason.RecordOnly), null)!;
        Assert.Equal(MeetingQueueAction.Transcribe, local.Action);
        Assert.Equal("base", local.WhisperModelOverride);
        Assert.Equal(DictationMessageKeys.SignInRequired, new MeetingTranscriptionQueue(new MeetingQueueDependencies
        {
            Library = library,
            Runner = Runner(),
            HasSession = () => false,
        }).PreflightError(whole));
    }
}
