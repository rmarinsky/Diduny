using Diduny.Win.Core.Engines.Switch;
using Diduny.Win.Core.Library;
using Diduny.Win.Core.Meetings;
using Diduny.Win.Core.Meetings.Engine;
using Diduny.Win.Core.Meetings.Translation;
using Diduny.Win.Core.Tests.Library;

namespace Diduny.Win.Core.Tests.Meetings.Engine;

// P6 integration (spec 11 sections 3.4, 6.2, 9.1): the meeting queue publishes each job to the processing board, runs
// the Me / Others labeler after an engine on this PC only, and runs translate / translateParts through the app's
// translate step (Mac QueueEngineRunner.translate), a failed Diduny text step keeping its own error.
public sealed class MeetingQueueWiringTests : LibraryTestBase
{
    private readonly RecordingsLibrary library;
    private readonly FakeBoard board = new();
    private readonly FakeLabeler labeler = new();
    private readonly List<(string Engine, string? Model, string Target)> translations = [];

    public MeetingQueueWiringTests()
    {
        library = new RecordingsLibrary(Paths, Options());
    }

    private Func<string, string?, string, string, CancellationToken, Task<string>>? Translate { get; set; }

    private MeetingTranscriptionQueue Queue() => new(new MeetingQueueDependencies
    {
        Library = library,
        Runner = new MeetingQueueEngineRunner(
            (_, _, _, _) => Task.FromResult(MeetingRunTranscript.Of("cloud text")),
            (engine, _, _, _) => Task.FromResult(new MeetingRunTranscript("local text", [new TimedTranscriptSegment { StartMilliseconds = 0, EndMilliseconds = 1000, Text = "local text" }])),
            translate: Translate ?? ((engine, model, _, target, _) =>
            {
                lock (translations)
                {
                    translations.Add((engine, model, target));
                }

                return Task.FromResult($"translated by {engine} into {target}");
            })),
        HasSession = () => true,
        LocalModelIsAvailable = _ => true,
        HasElevenLabsKey = () => true,
        Board = board,
        Labeler = labeler,
        WorkDirectory = Path.Combine(Root, "work"),
    });

    private async Task<Guid> MeetingAsync(RecordingType type = RecordingType.Meeting)
    {
        await library.LoadAsync(TestContext.Current.CancellationToken);
        var wav = WavSlice.WavFile(new short[16000 * 4]);
        return (await library.AddAsync(wav, new NewRecording { Type = type, DurationSeconds = 4 }, forceSave: true))!.Value;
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

    [Fact]
    public async Task Each_job_starts_and_finishes_on_the_board_with_its_kind_and_lane()
    {
        var cloud = await MeetingAsync();
        var local = await MeetingAsync();
        var queue = Queue();
        Assert.True(queue.Enqueue(cloud, new MeetingQueueRequest(MeetingQueueAction.TranscribeDiarize)));
        Assert.True(queue.Enqueue(local, new MeetingQueueRequest(MeetingQueueAction.Translate) { EngineOverride = MeetingEngineIds.Whisper, TargetLanguage = "en" }));
        await UntilIdleAsync(queue);

        Assert.Contains(("start", cloud, WorkKind.Transcription, (WorkLane?)WorkLane.Cloud), board.Calls);
        Assert.Contains(("finish", cloud, WorkKind.Transcription, (WorkLane?)null), board.Calls);
        Assert.Contains(("start", local, WorkKind.Translation, (WorkLane?)WorkLane.OnThisPc), board.Calls);
        Assert.Contains(("finish", local, WorkKind.Translation, (WorkLane?)null), board.Calls);
        Assert.Equal(4, board.Calls.Count);
    }

    [Fact]
    public async Task A_local_engine_meeting_is_labelled_a_cloud_one_is_not()
    {
        var local = await MeetingAsync();
        var cloud = await MeetingAsync();
        var queue = Queue();
        Assert.True(queue.Enqueue(local, new MeetingQueueRequest(MeetingQueueAction.Transcribe) { EngineOverride = MeetingEngineIds.Whisper }));
        Assert.True(queue.Enqueue(cloud, new MeetingQueueRequest(MeetingQueueAction.TranscribeDiarize)));
        await UntilIdleAsync(queue);

        Assert.Equal([local], labeler.Calls);
        Assert.Contains("Me:", Saved(local).TranscriptionText, StringComparison.Ordinal);
        Assert.Equal("cloud text", Saved(cloud).TranscriptionText);
    }

    [Fact]
    public async Task Speaker_labels_off_and_translations_are_never_labelled()
    {
        var off = await MeetingAsync();
        var translated = await MeetingAsync();
        var queue = Queue();
        Assert.True(queue.Enqueue(off, new MeetingQueueRequest(MeetingQueueAction.Transcribe) { EngineOverride = MeetingEngineIds.Whisper, SpeakerLabels = false }));
        await UntilIdleAsync(queue);
        Assert.True(queue.Enqueue(translated, new MeetingQueueRequest(MeetingQueueAction.Translate) { EngineOverride = MeetingEngineIds.Whisper, TargetLanguage = "uk" }));
        await UntilIdleAsync(queue);
        Assert.Empty(labeler.Calls);
    }

    [Fact]
    public async Task Translate_after_Stop_runs_the_translate_step_and_saves_a_translated_row()
    {
        var id = await MeetingAsync(RecordingType.MeetingTranslation);
        var queue = Queue();
        Assert.True(queue.Enqueue(id, new MeetingQueueRequest(MeetingQueueAction.Translate)
        {
            EngineOverride = MeetingEngineIds.Whisper,
            WhisperModelOverride = "ggml-base",
            TargetLanguage = "uk",
        }));
        await UntilIdleAsync(queue);

        Assert.Equal([(MeetingEngineIds.Whisper, (string?)"ggml-base", "uk")], translations);
        var row = Saved(id);
        Assert.Equal(ProcessingStatus.Translated, row.Status);
        Assert.Equal("translated by local-whisper into uk", row.TranscriptionText);
        Assert.Equal("uk", row.TranslationTargetLanguageCode);
    }

    [Fact]
    public async Task TranslateParts_keeps_the_live_text_and_translates_only_the_rest()
    {
        var id = await MeetingAsync(RecordingType.MeetingTranslation);
        var queue = Queue();
        Assert.True(queue.Enqueue(id, new MeetingQueueRequest(MeetingQueueAction.TranslateParts)
        {
            TargetLanguage = "en",
            Parts =
            [
                new MeetingTranscriptPart.LiveText("live part"),
                new MeetingTranscriptPart.AfterStop(new AudioTrimRange { StartSeconds = 2, EndSeconds = 4 }, MeetingEngineIds.Whisper),
            ],
        }));
        await UntilIdleAsync(queue);

        Assert.Equal([(MeetingEngineIds.Whisper, (string?)null, "en")], translations);
        Assert.Equal("live part\n\ntranslated by local-whisper into en", Saved(id).TranscriptionText);
        Assert.Equal(ProcessingStatus.Translated, Saved(id).Status);
    }

    [Fact]
    public async Task A_failed_Diduny_text_step_fails_the_row_with_its_own_error()
    {
        Translate = (_, _, _, _, _) => throw new MeetingTranslationStepException();
        var id = await MeetingAsync(RecordingType.MeetingTranslation);
        var queue = Queue();
        Assert.True(queue.Enqueue(id, new MeetingQueueRequest(MeetingQueueAction.Translate) { EngineOverride = MeetingEngineIds.Whisper, TargetLanguage = "uk" }));
        await UntilIdleAsync(queue);

        Assert.Equal(ProcessingStatus.Failed, Saved(id).Status);
        Assert.Equal(MeetingTranslationKeys.StepFailed, Saved(id).ErrorMessage);
    }

    [Fact]
    public async Task Queued_cloud_run_gets_the_linked_calendar_meeting_for_user_context()
    {
        // P7 B (spec 12 section 3.5, Mac transcribeViaJobs(calendarMeeting:)).
        var id = await MeetingAsync();
        var start = DateTimeOffset.UtcNow;
        var meeting = new Core.Calendar.CalendarMeeting { Id = "e1", CalendarId = "work", Title = "Standup", Start = start, End = start.AddMinutes(30) };
        Assert.True(await library.LinkCalendarMeetingAsync(id, meeting));
        var seen = new List<Core.Calendar.CalendarMeeting?>();
        var queue = new MeetingTranscriptionQueue(new MeetingQueueDependencies
        {
            Library = library,
            Runner = new MeetingQueueEngineRunner(
                (_, _, _, _) => Task.FromResult(MeetingRunTranscript.Of("without meeting")),
                (_, _, _, _) => Task.FromResult(MeetingRunTranscript.Of("local")))
            {
                CloudForMeeting = (_, _, _, linked, _) =>
                {
                    lock (seen)
                    {
                        seen.Add(linked);
                    }

                    return Task.FromResult(MeetingRunTranscript.Of("with meeting"));
                },
            },
            HasSession = () => true,
            LocalModelIsAvailable = _ => true,
            HasElevenLabsKey = () => true,
            WorkDirectory = Path.Combine(Root, "work"),
        });

        Assert.True(queue.Enqueue(id, new MeetingQueueRequest(MeetingQueueAction.TranscribeDiarize)));
        await UntilIdleAsync(queue);

        Assert.Equal("e1", Assert.Single(seen)?.Id);
        Assert.Equal("with meeting", Saved(id).TranscriptionText);
    }

    private sealed class FakeBoard : IProcessingBoard
    {
        private readonly Lock gate = new();

        public List<(string Call, Guid Id, WorkKind Kind, WorkLane? Lane)> Calls { get; } = [];

        public void Start(Guid recordingId, WorkKind kind, WorkLane lane)
        {
            lock (gate)
            {
                Calls.Add(("start", recordingId, kind, lane));
            }
        }

        public void Update(Guid recordingId, WorkKind kind, double? fraction)
        {
        }

        public void Finish(Guid recordingId, WorkKind kind)
        {
            lock (gate)
            {
                Calls.Add(("finish", recordingId, kind, null));
            }
        }
    }

    private sealed class FakeLabeler : IMeetingSpeakerLabeler
    {
        public List<Guid> Calls { get; } = [];

        public Task<(string Text, IReadOnlyList<TimedTranscriptSegment> Segments)> LabelAsync(
            Recording recording,
            string text,
            IReadOnlyList<TimedTranscriptSegment> segments,
            CancellationToken cancellationToken)
        {
            lock (Calls)
            {
                Calls.Add(recording.Id);
            }

            IReadOnlyList<TimedTranscriptSegment> labelled = [.. segments.Select(s => s with { Speaker = "Me" })];
            return Task.FromResult((text, labelled));
        }
    }
}
