using Diduny.Win.Core.Engines;
using Diduny.Win.Core.Languages;
using Diduny.Win.Core.Library;
using Diduny.Win.Core.Meetings;
using Diduny.Win.Core.Meetings.Translation;
using Diduny.Win.Core.Tests.Library;

namespace Diduny.Win.Core.Tests.Meetings.Translation;

// Port of: RecoveryMeetingTranslationTests (DidunyTests/RecoveryMeetingTranslationTests.swift): a recovered Translate
// meeting is saved and handed to the queue once (the same path as Stop), never translated in the recovery itself.
public sealed class RecoveryMeetingTranslationTests : LibraryTestBase
{
    private readonly RecordingsLibrary library;
    private readonly InProgressRecordingStore store;
    private readonly FakeTranscriptionQueue inner = new();
    private readonly FakeTranslationEngines engines = new();
    private readonly List<MeetingTranslationJob> jobs = [];
    private readonly MeetingTranslationQueue queue;
    private readonly MeetingRecoveryService service;

    public RecoveryMeetingTranslationTests()
    {
        library = new RecordingsLibrary(Paths, Options());
        store = new InProgressRecordingStore(Paths.InProgressRecordingsDirectory);
        var pair = new TranslationLanguagePair("en", "uk");
        queue = new MeetingTranslationQueue(
            inner,
            library,
            job =>
            {
                jobs.Add(job);
                return engines.Runner;
            },
            recording => (MeetingTranslationRouting.RecoveryTarget(recording.TranslationTargetLanguageCode, pair), new RunTimeRoute(MeetingEngineIds.ElevenLabs, null, null)),
            action => action());
        service = new MeetingRecoveryService(library, store, queue, Clock);
    }

    private Guid CrashedTranslation()
    {
        var id = Guid.NewGuid();
        var path = MeetingAudio.WriteChunk(store.ChunkPath(id, 1), 1);
        store.WriteManifest(new InProgressRecordingManifest
        {
            Id = id,
            SchemaVersion = 1,
            Type = InProgressRecordingManifest.RecordingTypeKind.MeetingTranslation,
            StartedAt = Now.AddMinutes(-5),
            AudioConfig = InProgressRecordingManifest.AudioConfigInfo.MeetingChunks,
            Chunks =
            [
                new()
                {
                    Index = 1,
                    Filename = InProgressRecordingStore.ChunkFileName(1),
                    ByteCount = new FileInfo(path).Length,
                    DurationSeconds = 1,
                    ClosedAt = Now,
                },
            ],
            LastWriteAt = Now.AddMinutes(-1),
            RecordingInterruptedBySleep = false,
        }, id);
        return id;
    }

    [Fact]
    public async Task Recover_and_transcribe_now_saves_the_audio_and_queues_one_translation_into_the_pairs_second_language()
    {
        var id = CrashedTranslation();
        await library.LoadAsync(TestContext.Current.CancellationToken);
        Assert.Equal([id], await service.PromoteOrphanedInProgressMeetingsAsync());
        Assert.Equal(RecordingType.MeetingTranslation, library.Items.Single(r => r.Id == id).Type);

        Assert.Equal(MeetingRecoveryService.Outcome.Completed, await service.ResolveAsync(id, MeetingRecoveryService.RecoveryAction.ProcessNow));
        await queue.LastJob;

        Assert.Empty(inner.Items);
        var job = Assert.Single(jobs);
        Assert.Equal((id, "uk", MeetingEngineIds.ElevenLabs), (job.RecordingId, job.Target, job.EngineId));
        Assert.Equal(["elevenlabs"], engines.Calls);
        var row = library.Items.Single(r => r.Id == id);
        Assert.Equal(ProcessingStatus.Translated, row.Status);
        Assert.Equal("[uk] elevenlabs text", row.TranscriptionText);
        Assert.Equal("uk", row.TranslationTargetLanguageCode);
        Assert.False(store.Exists(id));
    }
}
