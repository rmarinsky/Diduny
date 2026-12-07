using Diduny.Win.Core.Audio;
using Diduny.Win.Core.Dictation;
using Diduny.Win.Core.Library;
using Diduny.Win.Core.Net;
using Diduny.Win.Core.Tests.Library;

namespace Diduny.Win.Core.Tests.Dictation;

// Port of: RecoveryRecordingProcessor.process (voice) and checkForOrphanedRecordings, as the Windows
// "Needs processing" row flow (P1 exit check). Skipped Swift tests: InProgressRecordingStoreTests and
// RecoveryMeetingTranslationTests (meeting recovery, P3).
public sealed class DictationRecoveryTests : LibraryTestBase
{
    private readonly FakeCloud cloud = new();
    private readonly FakeSettings settings = new();
    private readonly FakeDelivery delivery = new();
    private readonly FakeFeedback feedback = new();
    private readonly RecordingsLibrary library;
    private readonly RecoveryStateManager recovery;
    private readonly DictationRecovery sut;

    public DictationRecoveryTests()
    {
        library = new RecordingsLibrary(Paths, Options());
        recovery = new RecoveryStateManager(Paths);
        sut = new DictationRecovery(library, recovery, cloud, settings, delivery, feedback);
    }

    /// <summary>A dictation WAV left in RecoveryAudio with its recovery state (2 s of audio).</summary>
    private string OrphanWav(RecoveryRecordingType type = RecoveryRecordingType.Voice)
    {
        var path = recovery.MakeRecordingPath();
        var writer = new Pcm16WavWriter(path);
        writer.Write(new short[32_000]);
        writer.Dispose();
        recovery.SaveState(new RecoveryState { TempFilePath = path, StartTime = Now.AddMinutes(-5), RecordingType = type });
        return path;
    }

    [Fact]
    public async Task Orphaned_dictation_becomes_a_needs_recovery_row()
    {
        await library.LoadAsync(TestContext.Current.CancellationToken);
        var wav = OrphanWav();

        var id = await sut.PromoteOrphanedRecordingAsync();

        var row = Assert.Single(library.Items);
        Assert.Equal(id, row.Id);
        Assert.Equal(ProcessingStatus.NeedsRecovery, row.Status);
        Assert.Equal(RecoverySource.OrphanedSession, row.RecoverySource);
        Assert.Equal(RecordingType.Voice, row.Type);
        Assert.Equal(2.0, row.DurationSeconds, 3);
        Assert.Equal(Now.AddMinutes(-5), row.CreatedAt);
        Assert.False(File.Exists(wav));
        Assert.Null(recovery.LoadState());
    }

    [Fact]
    public async Task State_without_its_file_is_cleared()
    {
        await library.LoadAsync(TestContext.Current.CancellationToken);
        File.Delete(OrphanWav());

        Assert.Null(await sut.PromoteOrphanedRecordingAsync());
        Assert.Null(recovery.LoadState());
        Assert.Empty(library.Items);
    }

    [Fact]
    public async Task Meeting_state_is_left_to_the_meeting_recovery()
    {
        await library.LoadAsync(TestContext.Current.CancellationToken);
        OrphanWav(RecoveryRecordingType.Meeting);

        Assert.Null(await sut.PromoteOrphanedRecordingAsync());
        Assert.NotNull(recovery.LoadState());
    }

    [Fact]
    public async Task Process_now_transcribes_copies_and_marks_transcribed()
    {
        await library.LoadAsync(TestContext.Current.CancellationToken);
        OrphanWav();
        var id = (await sut.PromoteOrphanedRecordingAsync())!.Value;
        cloud.Transcribe = (_, _) => Task.FromResult("Recovered text.");
        cloud.Clean = (text, _) => Task.FromResult(text);

        var text = await sut.ProcessAsync(id, TestContext.Current.CancellationToken);

        Assert.Equal("recovered text", text);
        var row = Assert.Single(library.Items);
        Assert.Equal(ProcessingStatus.Transcribed, row.Status);
        Assert.Equal("recovered text", row.TranscriptionText);
        Assert.Equal(RecoverySource.OrphanedSession, row.RecoverySource);
        Assert.Equal([("recovered text", false, (int?)null)], delivery.Deliveries);
        Assert.Equal("fLaC"u8.ToArray(), cloud.Uploads.Single()[..4]);
        Assert.Equal(1, feedback.Sounds);
    }

    [Fact]
    public async Task Process_failure_marks_the_row_failed()
    {
        await library.LoadAsync(TestContext.Current.CancellationToken);
        OrphanWav();
        var id = (await sut.PromoteOrphanedRecordingAsync())!.Value;
        cloud.Transcribe = (_, _) => throw new UsageLimitExceededException(2, 2);

        Assert.Null(await sut.ProcessAsync(id, TestContext.Current.CancellationToken));

        var row = Assert.Single(library.Items);
        Assert.Equal(ProcessingStatus.Failed, row.Status);
        Assert.Equal(DictationMessageKeys.CloudLimitNoLocalModel, row.ErrorMessage);
        Assert.Empty(delivery.Deliveries);
    }

    [Fact]
    public async Task Orphaned_translation_keeps_its_target_and_process_translates()
    {
        await library.LoadAsync(TestContext.Current.CancellationToken);
        var path = recovery.MakeRecordingPath();
        using (var writer = new Pcm16WavWriter(path))
        {
            writer.Write(new short[32_000]);
        }

        recovery.SaveState(new RecoveryState
        {
            TempFilePath = path,
            StartTime = Now,
            RecordingType = RecoveryRecordingType.Translation,
            TranslationTargetLanguage = "pl",
            TranslationLanguageHints = ["uk", "pl"],
        });
        var id = (await sut.PromoteOrphanedRecordingAsync())!.Value;
        cloud.Translate = (_, _) => Task.FromResult("Dzień dobry; jak się masz.");
        cloud.Clean = (text, _) => Task.FromResult(text);

        var text = await sut.ProcessAsync(id, TestContext.Current.CancellationToken);

        Assert.Equal("dzień dobry, jak się masz", text);
        var row = Assert.Single(library.Items);
        Assert.Equal(RecordingType.Translation, row.Type);
        Assert.Equal("pl", row.TranslationTargetLanguageCode);
        Assert.Equal(ProcessingStatus.Transcribed, row.Status);
        Assert.Equal("pl", cloud.Translations.Single().Target);
    }

    [Fact]
    public async Task Save_audio_only_keeps_the_row_unprocessed()
    {
        await library.LoadAsync(TestContext.Current.CancellationToken);
        OrphanWav();
        var id = (await sut.PromoteOrphanedRecordingAsync())!.Value;

        Assert.True(await sut.SaveAudioOnlyAsync(id));

        Assert.Equal(ProcessingStatus.Unprocessed, Assert.Single(library.Items).Status);
    }
}
