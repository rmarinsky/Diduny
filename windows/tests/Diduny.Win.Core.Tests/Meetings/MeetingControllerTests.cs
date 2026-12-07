using Diduny.Win.Core.Dictation;
using Diduny.Win.Core.Library;
using Diduny.Win.Core.Meetings;
using Diduny.Win.Core.Realtime;
using Diduny.Win.Core.Settings;
using Diduny.Win.Core.Tests.Library;
using Diduny.Win.Core.Tests.TestSupport;

namespace Diduny.Win.Core.Tests.Meetings;

// Port of: the meeting flows of MeetingLiveLibraryRowTests (test_beginMeetingRecording_createsRecordingStatusRowWithoutAudio,
// test_abandonMeetingForRecovery_releasesRecorderSleepTokenAndKeepsRowRecoverable) and the spec 03 section 2 state
// machine (start, stop, cancel, sleep, source loss, silence auto-stop) against fakes of every port.
public sealed class MeetingControllerTests : LibraryTestBase
{
    private readonly FakeMeetingAudioSources sources = new();
    private readonly FakePowerEvents power = new();
    private readonly FakeMeetingCloud cloud = new();
    private readonly FakeTranscriptionQueue queue = new();
    private readonly FakeMeetingDelivery delivery = new();
    private readonly FakeMeetingFeedback feedback = new();
    private readonly FakeMeetingKeyboard keyboard = new();
    private readonly FakeMeetingHost host = new();
    private readonly FakeMeetingSettings settings = new();
    private readonly MeetingTestClock clock = new();
    private readonly RecordingsLibrary library;
    private readonly InProgressRecordingStore store;
    private readonly RecoveryStateManager recovery;
    private readonly MeetingController controller;

    public MeetingControllerTests()
    {
        library = new RecordingsLibrary(Paths, Options());
        store = new InProgressRecordingStore(Paths.InProgressRecordingsDirectory);
        recovery = new RecoveryStateManager(Paths);
        controller = new MeetingController(new MeetingControllerDependencies
        {
            AudioSources = sources,
            Power = power,
            Cloud = cloud,
            Queue = queue,
            Delivery = delivery,
            Feedback = feedback,
            Keyboard = keyboard,
            Host = host,
            Settings = settings,
            Library = library,
            Store = store,
            Recovery = recovery,
            Scheduler = new ManualScheduler(),
            Delay = new HeldDelays().Delay,
            Clock = clock,
            MonotonicClock = clock,
            WorkQueue = new InlineMeetingWorkQueue(),
            IsSpeech = samples => samples.Any(s => Math.Abs(s) > 0.01f),
        });
    }

    private Guid Id { get; set; }

    private async Task StartAsync()
    {
        await library.LoadAsync(TestContext.Current.CancellationToken);
        await controller.ToggleAsync();
        Assert.Equal(MeetingState.Recording, controller.State);
        Id = controller.RecordingId!.Value;
    }

    private void Talk(double seconds, bool microphone = true, bool silent = false)
    {
        for (var i = 0; i < Math.Round(seconds * 10); i++)
        {
            clock.Advance(0.1);
            sources.System.Emit(silent ? MeetingAudio.Silence() : MeetingAudio.Tone());
            if (microphone)
            {
                sources.Microphone.Emit(MeetingAudio.Tone());
            }
        }
    }

    private Recording Saved => library.Items.Single(r => r.Id == Id);

    private long? LibraryFrames => MeetingWav.FrameCount(library.AudioPath(Saved));

    private static async Task WaitForAsync(Func<bool> condition)
    {
        for (var i = 0; i < 500 && !condition(); i++)
        {
            await Task.Delay(10, TestContext.Current.CancellationToken);
        }

        Assert.True(condition());
    }

    private void AssertReleased()
    {
        Assert.False(host.KeepAwakeHeld);
        Assert.False(keyboard.EscapeActive);
        Assert.False(keyboard.ChapterActive);
        Assert.Null(recovery.LoadState());
    }

    // MARK: - Start and stop

    [Fact]
    public async Task Start_records_with_a_live_session_a_recording_row_and_held_keys()
    {
        await StartAsync();
        Assert.Equal([MeetingState.Processing, MeetingState.Recording], feedback.States);
        Assert.True(host.KeepAwakeHeld);
        Assert.True(keyboard.EscapeActive);
        Assert.True(controller.IsChapterHotkeyActive);
        Assert.Equal(1, cloud.Prefetches);
        Assert.Equal(["uk", "en"], cloud.Session.Options!.LanguageHints);
        Assert.True(cloud.Session.Options.EnableSpeakerDiarization);
        Assert.Equal("usb-mic", sources.RequestedMicrophone);
        Assert.Equal(ProcessingStatus.Recording, Saved.Status);
        Assert.True(store.Exists(Id));
        Assert.Equal(RecoveryRecordingType.Meeting, recovery.LoadState()!.RecordingType);

        Talk(1);
        Assert.Equal(16000 * 2, cloud.Session.AudioBytes);
    }

    [Fact]
    public async Task Stop_with_accepted_live_text_pastes_the_cleaned_text_and_saves_the_transcript()
    {
        await StartAsync();
        Talk(5);
        cloud.Session.Say("hello team");
        var session = cloud.Session;
        await controller.ToggleAsync();

        Assert.Equal(MeetingState.Success, controller.State);
        Assert.IsType<MeetingStopPlan.KeepLiveText>(controller.LastStopPlan);
        Assert.Equal(RealtimeFinalizeProfile.Safe, session.FinalizeProfile);
        Assert.Equal(["hello team"], cloud.CleanCalls);
        Assert.Equal([("cleaned hello team", true, (int?)42)], delivery.Deliveries);
        Assert.Equal(ProcessingStatus.Transcribed, Saved.Status);
        Assert.Equal("cleaned hello team", Saved.TranscriptionText);
        Assert.Equal(5 * 16000, LibraryFrames);
        Assert.NotNull(library.TracksPath(Id));
        Assert.False(store.Exists(Id));
        Assert.Empty(queue.Items);
        Assert.Equal(1, feedback.Sounds);
        AssertReleased();
    }

    [Fact]
    public async Task Live_text_after_a_dropped_buffer_is_rejected_and_the_recording_is_queued_with_it_as_fallback()
    {
        await StartAsync();
        Talk(2);
        cloud.Session.Say("partial");
        cloud.Session.DidDropAudio = true;
        await controller.ToggleAsync();

        Assert.Equal(new MeetingStopPlan.WholeRecording(MeetingEngineIds.DidunyCloud, null, MeetingStopPlan.PlanReason.LiveTextRejected), controller.LastStopPlan);
        Assert.Equal([(Id, QueueJournalEntry.QueueAction.TranscribeDiarize, (string?)"[00:00] partial")], queue.Items);
        Assert.Contains(MeetingMessageKeys.TranscribingInBackground, feedback.InfoKeys);
        Assert.Empty(delivery.Deliveries);
        Assert.Equal(ProcessingStatus.Processing, Saved.Status);
        Assert.Equal(MeetingState.Success, controller.State);
    }

    [Fact]
    public async Task A_reconnect_also_rejects_the_live_text()
    {
        await StartAsync();
        Talk(1);
        cloud.Session.Status(RealtimeConnectionStatus.Reconnecting(1));
        await WaitForAsync(() => Saved.StatusDetail == MeetingMessageKeys.LiveReconnecting);
        cloud.Session.Say("text");
        await controller.ToggleAsync();
        Assert.Single(queue.Items);
    }

    [Fact]
    public async Task Signed_out_records_only_and_keeps_the_row_unprocessed()
    {
        cloud.CanOfferCloudTranscription = false;
        await StartAsync();
        Assert.Empty(cloud.Sessions);
        Talk(1);
        await controller.ToggleAsync();

        Assert.IsType<MeetingStopPlan.SaveOnly>(controller.LastStopPlan);
        Assert.Equal(ProcessingStatus.Unprocessed, Saved.Status);
        Assert.Equal([MeetingMessageKeys.NothingCanTranscribe], feedback.Notices.Select(n => n.Key));
        Assert.Equal(16000, LibraryFrames);
        Assert.False(store.Exists(Id));
    }

    [Fact]
    public async Task Another_recording_blocks_the_start()
    {
        host.IsAnotherRecordingActive = true;
        await controller.ToggleAsync();
        Assert.Equal(MeetingState.Idle, controller.State);
        Assert.Equal([DictationMessages.StopCurrentRecordingFirst.Key], feedback.InfoKeys);
        Assert.Empty(store.AllInProgressRecordingIds());
        Assert.False(sources.System.Started);
    }

    [Fact]
    public async Task Chapters_number_up_and_reach_the_row()
    {
        controller.AddChapter(); // idle: ignored
        await StartAsync();
        Talk(3);
        controller.AddChapter();
        Talk(2);
        controller.AddChapter();
        await controller.ToggleAsync();

        Assert.Equal(["Chapter 1", "Chapter 2"], Saved.Chapters!.Select(c => c.Label));
        Assert.Equal(3, Saved.Chapters![0].TimestampSeconds, 3);
        Assert.Equal(5, Saved.Chapters[1].TimestampSeconds, 3);
        Assert.Equal(2, feedback.Infos.Count(i => i.Key == MeetingMessageKeys.ChapterAdded));
        Assert.False(controller.IsChapterHotkeyActive);
    }

    // MARK: - Cancel

    [Fact]
    public async Task Cancel_keeping_audio_saves_it_unprocessed()
    {
        await StartAsync();
        Talk(2);
        var session = cloud.Session;
        await controller.CancelFromEscapeAsync(keepAudio: true);

        Assert.Equal(MeetingState.Idle, controller.State);
        Assert.Equal(ProcessingStatus.Unprocessed, Saved.Status);
        Assert.Equal(2 * 16000, LibraryFrames);
        Assert.Null(session.FinalizeProfile);
        Assert.Equal(1, session.Disconnects);
        Assert.False(store.Exists(Id));
        Assert.Equal(DictationMessages.CancelledMessage(true).Key, feedback.Infos[^1].Key);
        Assert.Empty(queue.Items);
        Assert.Empty(delivery.Deliveries);
        AssertReleased();
    }

    [Fact]
    public async Task Cancel_without_keeping_audio_removes_the_row_and_the_folder()
    {
        await StartAsync();
        Talk(2);
        await controller.CancelFromEscapeAsync(keepAudio: false);

        Assert.Equal(MeetingState.Idle, controller.State);
        Assert.DoesNotContain(library.Items, r => r.Id == Id);
        Assert.False(store.Exists(Id));
        Assert.True(sources.System.Disposed);
        Assert.Equal(DictationMessages.CancelledMessage(false).Key, feedback.Infos[^1].Key);
        AssertReleased();
    }

    // MARK: - Sources

    [Fact]
    public async Task Microphone_lost_mid_meeting_keeps_recording_system_audio_only()
    {
        await StartAsync();
        Talk(2);
        sources.Microphone.Raise(MeetingSourceStatus.Lost);
        Assert.Contains(MeetingMessageKeys.MicrophoneLost, feedback.InfoKeys);
        Talk(3, microphone: false);
        Assert.Equal(MeetingState.Recording, controller.State);
        await controller.ToggleAsync();

        Assert.Equal(MeetingState.Success, controller.State);
        Assert.Equal(5 * 16000, LibraryFrames);
    }

    [Fact]
    public async Task Microphone_that_cannot_start_leaves_a_system_only_meeting()
    {
        sources.MicrophoneStartError = new InvalidOperationException("no device");
        await StartAsync();
        Assert.Contains(MeetingMessageKeys.MicrophoneUnavailable, feedback.InfoKeys);
        Talk(1, microphone: false);
        await controller.ToggleAsync();
        Assert.Equal(16000, LibraryFrames);
    }

    [Fact]
    public async Task System_audio_lost_and_back_shows_both_messages()
    {
        await StartAsync();
        sources.System.Raise(MeetingSourceStatus.Lost);
        sources.System.Raise(MeetingSourceStatus.Recovered);
        Assert.Equal([MeetingMessageKeys.SystemAudioLost, MeetingMessageKeys.SystemAudioRecovered], feedback.InfoKeys);
        Assert.Equal(MeetingState.Recording, controller.State);
    }

    [Fact]
    public async Task Capture_failure_ends_the_meeting_for_recovery()
    {
        await StartAsync();
        Talk(1);
        sources.System.Raise(MeetingSourceStatus.Unavailable);
        await WaitForAsync(() => controller.State == MeetingState.Error);

        Assert.Equal(MeetingMessageKeys.CaptureFailed, feedback.LastError!.Key);
        Assert.Equal(ProcessingStatus.NeedsRecovery, Saved.Status);
        Assert.True(store.Exists(Id));
        AssertReleased();
    }

    [Fact]
    public async Task File_creation_failure_is_an_error_before_recording()
    {
        if (Directory.Exists(Paths.InProgressRecordingsDirectory))
        {
            Directory.Delete(Paths.InProgressRecordingsDirectory, recursive: true);
        }

        File.WriteAllText(Paths.InProgressRecordingsDirectory, "a file where the folder should be");
        await library.LoadAsync(TestContext.Current.CancellationToken);
        await controller.ToggleAsync();

        Assert.Equal(MeetingState.Error, controller.State);
        Assert.Equal(MeetingMessageKeys.FileCreationFailed, feedback.LastError!.Key);
        Assert.Equal(1, cloud.Session.Disconnects);
        Assert.False(host.KeepAwakeHeld);
    }

    // MARK: - Sleep (spec 03 section 2.4)

    [Fact]
    public async Task Sleep_during_a_meeting_flushes_then_ends_it_for_recovery_on_wake()
    {
        await StartAsync();
        Talk(3);
        power.Suspend();

        var manifest = store.ReadManifest(Id)!;
        Assert.True(manifest.RecordingInterruptedBySleep);
        Assert.NotNull(manifest.Chunks[0].ClosedAt);
        Assert.Equal(3 * 16000, MeetingWav.FrameCount(store.ChunkPath(Id, 1)));
        Assert.False(host.KeepAwakeHeld);

        clock.Advance(3600);
        power.Resume();
        await WaitForAsync(() => controller.State == MeetingState.Idle);

        Assert.Contains(MeetingMessageKeys.StoppedBySleep, feedback.InfoKeys);
        Assert.Equal(ProcessingStatus.NeedsRecovery, Saved.Status);
        Assert.True(store.Exists(Id));
        AssertReleased();

        var service = new MeetingRecoveryService(library, store, queue, clock);
        Assert.Equal(MeetingRecoveryService.Outcome.Completed, await service.ResolveAsync(Id, MeetingRecoveryService.RecoveryAction.SaveAudioOnly));
        Assert.Equal(3 * 16000, LibraryFrames);
    }

    [Fact]
    public async Task Wake_without_a_meeting_does_nothing()
    {
        await library.LoadAsync(TestContext.Current.CancellationToken);
        power.Suspend();
        power.Resume();
        Assert.Equal(MeetingState.Idle, controller.State);
        Assert.Empty(feedback.Infos);
    }

    // MARK: - Silence auto-stop

    [Fact]
    public async Task Silence_auto_stop_counts_down_then_stops()
    {
        settings.SilenceAutoStopEnabled = true;
        settings.SilenceAutoStopSeconds = 5;
        settings.AudioSource = MeetingAudioSource.SystemOnly;
        await StartAsync();
        Talk(1);
        Talk(1.5, microphone: false, silent: true);
        Assert.Empty(feedback.Countdowns);
        Talk(4, microphone: false, silent: true);
        await WaitForAsync(() => controller.State == MeetingState.Success);
        await controller.SilenceStopCompletion; // the folder cleanup runs after Success; Dispose deletes the folder

        Assert.Equal([3, 2, 1, null], feedback.Countdowns.Distinct());
    }

    [Fact]
    public async Task Silence_auto_stop_is_off_by_default()
    {
        settings.AudioSource = MeetingAudioSource.SystemOnly;
        await StartAsync();
        Talk(120, microphone: false, silent: true);
        Assert.Equal(MeetingState.Recording, controller.State);
        Assert.Empty(feedback.Countdowns);
    }
}
