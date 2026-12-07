using Diduny.Win.Core.Dictation;
using Diduny.Win.Core.Library;
using Diduny.Win.Core.Net;
using Diduny.Win.Core.Realtime;
using Diduny.Win.Core.Tests.Library;
using Diduny.Win.Core.Tests.TestSupport;

namespace Diduny.Win.Core.Tests.Dictation;

// Port of: RecordingFeedbackControllerTests (DidunyTests/RecordingFeedbackControllerTests.swift), the voice tests:
// stopCancelsStartingVoiceRecording, stopDoesNotCancelFinalizingVoiceRecording, holdReleaseDuringStartIsHonoredAfterStart,
// holdReleaseWhileFinalizingIsIgnored, canceledDictationIsNotCopiedOrPasted, finishedDictationIsCopiedAndPasted.
// Skipped: notchSurfaceSkipsLiveTranscriptTokens, surfaceFlipMidRecordingDoesNotRerouteSession and the other
// DictationOverlayController tests (notch dropped, DECISIONS 7; the panel is the app layer), the translation and
// meeting variants (P2, P3).
// The rest: the spec 01 section 2 flows (start, stop, cancel, errors) against fakes of every port.
public sealed class DictationControllerTests : LibraryTestBase
{
    private readonly FakeMicrophone mic = new();
    private readonly FakeDelivery delivery = new();
    private readonly FakeFeedback feedback = new();
    private readonly FakeKeyboard keyboard = new();
    private readonly FakeHost host = new();
    private readonly FakeSettings settings = new();
    private readonly FakeCloud cloud = new();
    private readonly FakeDelays delays = new();
    private readonly ManualScheduler scheduler = new();
    private readonly RecordingsLibrary library;
    private readonly RecoveryStateManager recovery;
    private readonly DictationController controller;
    private readonly List<(string Text, bool Pasted)> historyDeliveries = [];

    public DictationControllerTests()
    {
        library = new RecordingsLibrary(Paths, Options());
        recovery = new RecoveryStateManager(Paths);
        controller = new DictationController(new DictationControllerDependencies
        {
            Microphone = mic,
            Delivery = delivery,
            Feedback = feedback,
            Keyboard = keyboard,
            Host = host,
            Settings = settings,
            Cloud = cloud,
            Library = library,
            Recovery = recovery,
            Scheduler = scheduler,
            Delay = delays.Delay,
            Clock = Clock,
            RecordDelivery = (text, pasted) => historyDeliveries.Add((text, pasted)),
        });
    }

    private async Task StartRecordingAsync()
    {
        await library.LoadAsync(TestContext.Current.CancellationToken);
        await controller.StartIfIdleAsync();
        Assert.Equal(DictationState.Recording, controller.State);
    }

    private void Speak(int chunks = 5)
    {
        for (var i = 0; i < chunks; i++)
        {
            mic.Emit(Pcm.Speech());
        }
    }

    private void AssertAllReleased()
    {
        Assert.False(host.KeepAwakeHeld);
        Assert.False(keyboard.EscapeActive);
        Assert.False(keyboard.ForceSubmitActive);
    }

    // MARK: - Start

    [Fact]
    public async Task Start_records_activates_keys_and_writes_recovery_state()
    {
        settings.PreferredDeviceUid = "mic-1";
        await StartRecordingAsync();

        Assert.Equal([DictationState.Processing, DictationState.Recording], feedback.States);
        Assert.Equal("mic-1", mic.RequestedDevice);
        Assert.Equal(1, cloud.Prefetches);
        Assert.True(host.KeepAwakeHeld);
        Assert.True(keyboard.EscapeActive);
        Assert.True(keyboard.ForceSubmitActive);
        Assert.NotNull(controller.RecordingStartTime);
        var options = cloud.Session.Options!;
        Assert.False(options.EnableSpeakerDiarization);
        Assert.True(options.StrictLanguageHints);
        Assert.Equal(["uk", "en"], options.LanguageHints);
        Assert.Equal(["um"], options.CleanupFillerWords!);
        var state = recovery.LoadState()!;
        Assert.Equal(RecoveryRecordingType.Voice, state.RecordingType);
        Assert.True(File.Exists(state.TempFilePath));
        Assert.StartsWith(Paths.RecoveryAudioDirectory, state.TempFilePath, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Another_mode_active_shows_stop_current_recording_first()
    {
        host.IsAnotherModeActive = true;
        await library.LoadAsync(TestContext.Current.CancellationToken);

        await controller.ToggleAsync();

        Assert.Equal(DictationState.Idle, controller.State);
        Assert.Empty(feedback.States);
        var info = Assert.Single(feedback.Infos);
        Assert.Equal(DictationMessageKeys.StopCurrentRecordingFirst, info.Key);
        Assert.Equal(TimeSpan.FromSeconds(1.5), info.Duration);
        Assert.Equal(0, mic.Starts);
        Assert.Equal(0, host.KeepAwakeBegins);
    }

    [Theory]
    [InlineData(typeof(MicrophoneAccessDeniedException), DictationMessageKeys.MicrophoneAccessRequired)]
    [InlineData(typeof(NoMicrophoneException), DictationMessageKeys.NoMicrophone)]
    [InlineData(typeof(TimeoutException), DictationMessageKeys.AudioDeviceError)]
    public async Task Microphone_start_errors_end_in_error_and_release_everything(Type errorType, string key)
    {
        mic.StartError = (Exception)Activator.CreateInstance(errorType)!;
        await library.LoadAsync(TestContext.Current.CancellationToken);

        await controller.StartIfIdleAsync();

        Assert.Equal(DictationState.Error, controller.State);
        Assert.Equal(key, feedback.Errors[^1]!.Key);
        Assert.Null(recovery.LoadState());
        Assert.Equal(1, cloud.Session.Disconnects);
        Assert.Empty(Directory.Exists(Paths.RecoveryAudioDirectory) ? Directory.GetFiles(Paths.RecoveryAudioDirectory) : []);
        AssertAllReleased();

        delays.ReleaseAll();
        Assert.Equal(DictationState.Idle, controller.State);
        Assert.Contains(TimeSpan.FromSeconds(2.0), delays.Requested);
    }

    [Fact]
    public async Task Signed_out_refuses_the_start()
    {
        cloud.IsSignedIn = false;
        await library.LoadAsync(TestContext.Current.CancellationToken);

        await controller.StartIfIdleAsync();

        Assert.Equal(DictationState.Error, controller.State);
        Assert.Equal(DictationMessageKeys.SignInRequired, feedback.Errors[^1]!.Key);
        Assert.Equal(0, mic.Starts);
    }

    [Fact]
    public async Task Fallback_device_shows_the_warning_and_clears_a_stale_preference()
    {
        settings.PreferredDeviceUid = "gone";
        mic.Result = new MicrophoneStartResult(FakeMicrophone.Device, UsedFallback: true, FallbackIsSystemDefault: true);

        await StartRecordingAsync();

        var warning = feedback.Warnings.Single(w => w is not null)!;
        Assert.Equal(DictationMessageKeys.MicrophoneFallback, warning.Key);
        Assert.Equal("Test Mic", warning.Arguments[0]);
        Assert.Null(settings.PreferredDeviceUid);
    }

    // MARK: - Stop

    [Fact]
    public async Task Hold_start_then_stop_pastes_and_saves_the_realtime_text()
    {
        await StartRecordingAsync();
        Speak();
        cloud.Session.Emit(new RealtimeToken("Hello world.", isFinal: true));
        cloud.Clean = (text, _) => Task.FromResult(text);

        await controller.StopIfRecordingAsync();

        Assert.Equal(DictationState.Success, controller.State);
        Assert.Equal("hello world", controller.LastTranscription);
        Assert.Equal([("hello world", true, (int?)4242)], delivery.Deliveries);
        Assert.Empty(cloud.Uploads);
        Assert.Equal(1, cloud.Session.Finalizes);
        Assert.NotEmpty(cloud.Session.Audio);
        var row = Assert.Single(library.Items);
        Assert.Equal(RecordingType.Voice, row.Type);
        Assert.Equal("hello world", row.TranscriptionText);
        Assert.Equal(ProcessingStatus.Transcribed, row.Status);
        Assert.EndsWith(".flac", row.AudioFileName, StringComparison.Ordinal);
        Assert.Equal("mic-1", row.SourceDevice!.Uid);
        Assert.Equal(1, feedback.Sounds);
        Assert.Null(recovery.LoadState());
        Assert.Empty(Directory.GetFiles(Paths.RecoveryAudioDirectory));
        AssertAllReleased();
        Assert.False(cloud.Session.HasListeners);

        delays.ReleaseAll();
        Assert.Equal(DictationState.Idle, controller.State);
        Assert.Contains(TimeSpan.FromSeconds(1.5), delays.Requested);
    }

    [Fact]
    public async Task Paste_goes_to_the_process_in_front_at_stop()
    {
        await StartRecordingAsync();
        cloud.Session.Emit(new RealtimeToken("text", isFinal: true));
        delivery.Foreground = 777;

        await controller.StopIfRecordingAsync();

        Assert.Equal(777, delivery.Deliveries.Single().Target);
    }

    [Fact]
    public async Task Empty_realtime_text_falls_back_to_http()
    {
        await StartRecordingAsync();
        Speak();
        mic.Tail.Add(Pcm.Speech());

        await controller.StopIfRecordingAsync();

        var upload = Assert.Single(cloud.Uploads);
        Assert.Equal("fLaC"u8.ToArray(), upload[..4]);
        // The server already cleaned it: no /clean call.
        Assert.Empty(cloud.CleanCalls);
        Assert.Equal("http text", controller.LastTranscription);
        Assert.Equal("http text", Assert.Single(library.Items).TranscriptionText);
    }

    [Fact]
    public async Task Server_cleaned_frame_is_used()
    {
        await StartRecordingAsync();
        cloud.Session.Emit(new RealtimeToken("um so hello", isFinal: true));
        cloud.Session.ServerCleanedText = "So hello";

        await controller.StopIfRecordingAsync();

        Assert.Equal("so hello", controller.LastTranscription);
        // Only the optimistic cleanup ran (then cancelled); no final /clean.
        Assert.Equal(["um so hello"], cloud.CleanCalls);
    }

    [Fact]
    public async Task The_protected_lexicon_spells_names_in_the_result()
    {
        cloud.Lexicon = TranscriptCleanupService.LocalLexiconPostprocess;
        await StartRecordingAsync();
        cloud.Session.Emit(new RealtimeToken("push to git hub", isFinal: true));
        cloud.Session.ServerCleanedText = "Push to git hub";

        await controller.StopIfRecordingAsync();

        Assert.Equal("push to GitHub", controller.LastTranscription);
    }

    [Fact]
    public async Task Cleaned_frame_is_ignored_without_the_finished_signal()
    {
        await StartRecordingAsync();
        cloud.Session.Emit(new RealtimeToken("raw", isFinal: true));
        cloud.Session.ServerCleanedText = "server";
        cloud.Session.FinishedSignal = false;

        await controller.StopIfRecordingAsync();

        Assert.Equal("cleaned raw", controller.LastTranscription);
    }

    [Fact]
    public async Task Optimistic_cleanup_is_reused_when_finalize_did_not_change_the_text()
    {
        await StartRecordingAsync();
        cloud.Session.Emit(new RealtimeToken("hello there", isFinal: true));

        await controller.StopIfRecordingAsync();

        Assert.Equal(["hello there"], cloud.CleanCalls);
        Assert.Equal([DictationController.RealtimeCleanupTimeout], cloud.CleanTimeouts);
        Assert.Equal("cleaned hello there", controller.LastTranscription);
    }

    [Fact]
    public async Task Cleanup_runs_again_when_finalize_changed_the_text()
    {
        await StartRecordingAsync();
        var session = cloud.Session;
        session.Emit(new RealtimeToken("hello", isFinal: true));
        session.OnFinalize = () => session.Emit(new RealtimeToken(" world", isFinal: true));

        await controller.StopIfRecordingAsync();

        Assert.Equal(["hello", "hello world"], cloud.CleanCalls);
        Assert.Equal("cleaned hello world", controller.LastTranscription);
    }

    [Fact]
    public async Task Spoken_commands_and_chat_formatting_apply_before_paste()
    {
        await StartRecordingAsync();
        cloud.Session.Emit(new RealtimeToken("Привіт кома як справи знак питання", isFinal: true));
        cloud.Clean = (text, _) => Task.FromResult(text);

        await controller.StopIfRecordingAsync();

        Assert.Equal("привіт, як справи?", controller.LastTranscription);
    }

    [Fact]
    public async Task Empty_result_is_no_speech_nothing_saved_recovery_cleared()
    {
        await StartRecordingAsync();
        mic.Emit(Pcm.Silence());

        await controller.StopIfRecordingAsync();

        Assert.Equal(DictationState.Idle, controller.State);
        Assert.Empty(cloud.Uploads);
        Assert.Empty(delivery.Deliveries);
        Assert.Empty(library.Items);
        Assert.Null(recovery.LoadState());
        var info = Assert.Single(feedback.Infos);
        Assert.Equal(DictationMessageKeys.NoSpeechDetected, info.Key);
        Assert.Equal(TimeSpan.FromSeconds(2.5), info.Duration);
        AssertAllReleased();
    }

    [Fact]
    public async Task Http_empty_text_is_no_speech()
    {
        await StartRecordingAsync();
        Speak();
        cloud.Transcribe = (_, _) => throw new TranscriptionException(TranscriptionError.EmptyTranscription);

        await controller.StopIfRecordingAsync();

        Assert.Equal(DictationState.Idle, controller.State);
        Assert.Empty(library.Items);
        Assert.Equal(DictationMessageKeys.NoSpeechDetected, feedback.Infos.Single().Key);
    }

    [Fact]
    public async Task Text_that_formats_to_nothing_is_no_speech()
    {
        await StartRecordingAsync();
        cloud.Session.Emit(new RealtimeToken("scratch that", isFinal: true));
        cloud.Clean = (text, _) => Task.FromResult(text);

        await controller.StopIfRecordingAsync();

        Assert.Equal(DictationState.Idle, controller.State);
        Assert.Empty(delivery.Deliveries);
        Assert.Empty(library.Items);
    }

    [Fact]
    public async Task Usage_limit_saves_the_audio_without_text_and_shows_the_limit()
    {
        await StartRecordingAsync();
        Speak();
        cloud.Transcribe = (_, _) => throw new UsageLimitExceededException(2, 2);

        await controller.StopIfRecordingAsync();

        Assert.Equal(DictationState.Error, controller.State);
        Assert.Equal(DictationMessageKeys.CloudLimitNoLocalModel, feedback.Errors[^1]!.Key);
        var row = Assert.Single(library.Items);
        Assert.Null(row.TranscriptionText);
        Assert.Equal(ProcessingStatus.Unprocessed, row.Status);
        Assert.Empty(delivery.Deliveries);
        Assert.Null(recovery.LoadState());
        AssertAllReleased();
    }

    [Theory]
    [InlineData(500, DictationMessageKeys.ApiError)]
    [InlineData(0, DictationMessageKeys.NetworkError)]
    public async Task Other_errors_save_the_audio_and_end_in_error(int status, string key)
    {
        await StartRecordingAsync();
        Speak();
        cloud.Transcribe = (_, _) => status == 0
            ? throw new HttpRequestException("offline")
            : throw new TranscriptionException(TranscriptionError.ApiError, status);

        await controller.StopIfRecordingAsync();

        Assert.Equal(DictationState.Error, controller.State);
        var error = feedback.Errors[^1]!;
        Assert.Equal(key, error.Key);
        if (status != 0)
        {
            Assert.Equal(500, error.Arguments[0]);
        }

        Assert.Null(Assert.Single(library.Items).TranscriptionText);
        Assert.Null(recovery.LoadState());
        AssertAllReleased();
    }

    [Fact]
    public async Task Paste_foreground_changed_is_still_success_and_disarms()
    {
        await StartRecordingAsync();
        cloud.Session.Emit(new RealtimeToken("text", isFinal: true));
        delivery.PasteOutcome = DeliveryOutcome.ForegroundChanged;
        Assert.True(controller.ArmForceSubmit());

        await controller.StopIfRecordingAsync();

        Assert.Equal(DictationState.Success, controller.State);
        Assert.Equal(["cleaned text"], delivery.Clipboard);
        Assert.False(controller.IsForceSubmitArmed);
        Assert.Empty(delivery.Submits);
        Assert.Single(library.Items);
    }

    [Fact]
    public async Task Elevated_target_shows_the_ctrl_v_toast()
    {
        await StartRecordingAsync();
        cloud.Session.Emit(new RealtimeToken("text", isFinal: true));
        delivery.PasteOutcome = DeliveryOutcome.CopiedOnlyElevated;

        await controller.StopIfRecordingAsync();

        Assert.Equal(DictationState.Success, controller.State);
        var info = Assert.Single(feedback.Infos);
        Assert.Equal("Toast_PasteElevated", info.Key);
        Assert.Equal(TimeSpan.FromSeconds(4), info.Duration);
    }

    [Fact]
    public async Task Force_submit_sends_the_key_80_ms_after_a_paste()
    {
        await StartRecordingAsync();
        cloud.Session.Emit(new RealtimeToken("send this", isFinal: true));
        delivery.Foreground = 99;

        await controller.ForceSubmitAsync();

        Assert.Equal([(int?)99], delivery.Submits);
        Assert.Contains(TimeSpan.FromMilliseconds(80), delays.Requested);
        Assert.False(controller.IsForceSubmitArmed);
    }

    [Fact]
    public async Task Force_submit_needs_auto_paste()
    {
        settings.AutoPaste = false;
        await StartRecordingAsync();
        cloud.Session.Emit(new RealtimeToken("text", isFinal: true));

        await controller.ForceSubmitAsync();

        Assert.Equal([("cleaned text", false, (int?)4242)], delivery.Deliveries);
        // Copied only: the clipboard history names no app (Mac recordDelivery pasted: false).
        Assert.Equal([("cleaned text", false)], historyDeliveries);
        Assert.Empty(delivery.Submits);
        Assert.False(controller.IsForceSubmitArmed);
    }

    [Fact]
    public async Task Plain_stop_never_submits_and_arming_needs_an_active_recording()
    {
        await library.LoadAsync(TestContext.Current.CancellationToken);
        Assert.False(controller.ArmForceSubmit());

        await controller.StartIfIdleAsync();
        cloud.Session.Emit(new RealtimeToken("text", isFinal: true));
        await controller.StopIfRecordingAsync();

        Assert.Empty(delivery.Submits);
        Assert.False(controller.ArmForceSubmit());
    }

    // MARK: - Stop during start (Swift holdReleaseDuringStartIsHonoredAfterStart and friends)

    [Fact]
    public async Task Hold_release_during_start_is_honored_after_start()
    {
        await library.LoadAsync(TestContext.Current.CancellationToken);
        mic.PendingStart = new TaskCompletionSource<MicrophoneStartResult>();
        var start = controller.StartIfIdleAsync();
        Assert.Equal(DictationState.Processing, controller.State);

        await controller.StopIfRecordingAsync();
        Assert.True(controller.StopRequestedDuringStart);

        cloud.Session.Emit(new RealtimeToken("quick", isFinal: true));
        mic.PendingStart.SetResult(new MicrophoneStartResult(FakeMicrophone.Device));
        await start;

        Assert.False(controller.StopRequestedDuringStart);
        Assert.Equal(1, mic.Stops);
        Assert.Equal(DictationState.Success, controller.State);
        Assert.Equal("cleaned quick", controller.LastTranscription);
        AssertAllReleased();
    }

    [Fact]
    public async Task Honor_runs_the_stop_once_and_clears_the_flag()
    {
        await library.LoadAsync(TestContext.Current.CancellationToken);
        mic.PendingStart = new TaskCompletionSource<MicrophoneStartResult>();
        var start = controller.StartIfIdleAsync();
        await controller.StopIfRecordingAsync();

        var stops = 0;
        Assert.True(await controller.HonorStopRequestedDuringStartAsync(() =>
        {
            stops += 1;
            return Task.CompletedTask;
        }));
        Assert.Equal(1, stops);
        Assert.False(controller.StopRequestedDuringStart);
        Assert.False(await controller.HonorStopRequestedDuringStartAsync(() => Task.CompletedTask));

        await controller.CancelAsync();
        await start;
        Assert.Equal(DictationState.Idle, controller.State);
    }

    [Fact]
    public async Task Hold_release_while_finalizing_does_not_queue_another_stop()
    {
        await StartRecordingAsync();
        Speak();
        var upload = new TaskCompletionSource<string>();
        cloud.Transcribe = (_, _) => upload.Task;
        var stop = controller.StopIfRecordingAsync();
        Assert.Equal(DictationState.Processing, controller.State);

        await controller.StopIfRecordingAsync();
        Assert.False(controller.StopRequestedDuringStart);

        upload.SetResult("done");
        await stop;
        Assert.Equal(1, mic.Stops);
        Assert.Equal(DictationState.Success, controller.State);
    }

    [Fact]
    public async Task Panel_stop_cancels_a_starting_recording()
    {
        await library.LoadAsync(TestContext.Current.CancellationToken);
        mic.PendingStart = new TaskCompletionSource<MicrophoneStartResult>();
        var start = controller.StartIfIdleAsync();

        await controller.StopFromPanelAsync();
        await start;

        Assert.Equal(DictationState.Idle, controller.State);
        Assert.Equal(0, mic.Stops);
        Assert.Empty(library.Items);
        AssertAllReleased();
    }

    [Fact]
    public async Task Panel_stop_does_not_cancel_a_finalizing_recording()
    {
        await StartRecordingAsync();
        Speak();
        var upload = new TaskCompletionSource<string>();
        cloud.Transcribe = (_, _) => upload.Task;
        var stop = controller.StopIfRecordingAsync();

        await controller.StopFromPanelAsync();
        Assert.Equal(DictationState.Processing, controller.State);

        upload.SetResult("done");
        await stop;
        Assert.Equal(DictationState.Success, controller.State);
    }

    // MARK: - Cancel

    [Fact]
    public async Task Cancel_keeps_the_audio_when_the_setting_is_on()
    {
        await StartRecordingAsync();
        Speak();

        await controller.CancelFromEscapeAsync(keepAudio: true);

        Assert.Equal(DictationState.Idle, controller.State);
        var row = Assert.Single(library.Items);
        Assert.Null(row.TranscriptionText);
        Assert.Equal(1, mic.Stops);
        Assert.Equal(DictationMessageKeys.CancelledAndSaved, feedback.Infos.Single().Key);
        Assert.Empty(delivery.Deliveries);
        Assert.Contains("handsFree", keyboard.Calls);
        Assert.Null(recovery.LoadState());
        Assert.Empty(Directory.GetFiles(Paths.RecoveryAudioDirectory));
        Assert.Equal(1, cloud.Session.Disconnects);
        Assert.Equal(0, cloud.Session.Finalizes);
        AssertAllReleased();
    }

    [Fact]
    public async Task Cancel_drops_the_audio_when_the_setting_is_off()
    {
        settings.EscapeCancelSaveAudio = false;
        await StartRecordingAsync();
        Speak();

        await controller.CancelFromEscapeAsync(keepAudio: false);

        Assert.Empty(library.Items);
        Assert.Equal(1, mic.Cancels);
        Assert.Equal(DictationMessageKeys.Cancelled, feedback.Infos.Single().Key);
        Assert.Empty(Directory.GetFiles(Paths.RecoveryAudioDirectory));
        AssertAllReleased();
    }

    [Fact]
    public async Task Toggle_while_processing_cancels_and_drops_the_result()
    {
        await StartRecordingAsync();
        Speak();
        var upload = new TaskCompletionSource<string>();
        cloud.Transcribe = (_, ct) =>
        {
            ct.Register(() => upload.TrySetCanceled(ct));
            return upload.Task;
        };
        var stop = controller.ToggleAsync();
        Assert.Equal(DictationState.Processing, controller.State);

        await controller.ToggleAsync();
        await stop;

        Assert.Equal(DictationState.Idle, controller.State);
        Assert.Empty(delivery.Deliveries);
        Assert.Empty(library.Items);
        AssertAllReleased();
    }

    [Fact]
    public async Task No_speech_gate_cancels_and_discards_at_480000_bytes()
    {
        await StartRecordingAsync();
        // 149 chunks of 3200 bytes = 476,800: still held.
        for (var i = 0; i < 149; i++)
        {
            mic.Emit(Pcm.Silence());
        }

        Assert.Equal(DictationState.Recording, controller.State);
        Assert.Empty(cloud.Session.Audio);

        mic.Emit(Pcm.Silence());
        mic.Emit(Pcm.Silence()); // 483,200 bytes: overflow

        Assert.Equal(DictationState.Idle, controller.State);
        Assert.Empty(library.Items);
        Assert.Equal(1, mic.Cancels);
        Assert.Equal(DictationMessageKeys.NoSpeechDetected, feedback.Infos.Single().Key);
        Assert.Null(recovery.LoadState());
        Assert.Empty(Directory.GetFiles(Paths.RecoveryAudioDirectory));
        AssertAllReleased();
    }

    [Fact]
    public async Task Speech_opens_the_gate_and_releases_the_held_audio()
    {
        await StartRecordingAsync();
        mic.Emit(Pcm.Silence());
        Assert.Empty(cloud.Session.Audio);

        mic.Emit(Pcm.Speech(3200));

        Assert.Equal(2, cloud.Session.Audio.Count);
    }

    [Fact]
    public async Task Failed_connect_detaches_the_socket_and_uses_http()
    {
        cloud.SessionFactory = () => new FakeRealtimeSession { ConnectError = RealtimeTranscriptionException.ConnectionFailed("x") };
        await StartRecordingAsync();
        Speak();

        await controller.StopIfRecordingAsync();

        Assert.Empty(cloud.Session.Audio);
        Assert.Equal(0, cloud.Session.Finalizes);
        Assert.Contains(feedback.Statuses, s => s is RealtimeConnectionStatus.FailedStatus);
        Assert.Single(cloud.Uploads);
        Assert.Equal(DictationState.Success, controller.State);
    }

    // MARK: - Feedback

    [Fact]
    public async Task Live_text_level_and_device_loss_reach_the_panel()
    {
        await StartRecordingAsync();
        cloud.Session.Emit(new RealtimeToken("Hello ", isFinal: true), new RealtimeToken("wor", isFinal: false));
        scheduler.Advance(0.1);
        mic.EmitLevel(0.5f);
        mic.LoseDevice();
        cloud.Session.EmitStatus(RealtimeConnectionStatus.Reconnecting(1));

        Assert.Equal(("Hello ", "wor"), feedback.LiveText.Single());
        Assert.Equal([0.5f], feedback.Levels);
        Assert.Equal(DictationMessageKeys.MicrophoneDisconnected, feedback.Infos.Single().Key);
        Assert.Equal(TimeSpan.FromSeconds(2), feedback.Infos.Single().Duration);
        Assert.Contains(RealtimeConnectionStatus.Reconnecting(1), feedback.Statuses);
    }

    [Theory]
    [InlineData(1, 3, DictationMessageKeys.EscapeProgressMany)]
    [InlineData(2, 3, DictationMessageKeys.EscapeProgressOne)]
    public async Task Escape_progress_hint(int pressed, int required, string key)
    {
        await StartRecordingAsync();

        controller.ShowEscapeProgress(pressed, required, "Esc");

        var info = feedback.Infos.Single();
        Assert.Equal(key, info.Key);
        Assert.Equal("Esc", info.Arguments[0]);
        Assert.Equal(TimeSpan.FromSeconds(1.5), info.Duration);
    }

    [Fact]
    public async Task State_changed_event_follows_the_flow()
    {
        var seen = new List<DictationState>();
        controller.StateChanged += seen.Add;
        await StartRecordingAsync();
        cloud.Session.Emit(new RealtimeToken("x", isFinal: true));
        await controller.StopIfRecordingAsync();
        delays.ReleaseAll();

        Assert.Equal(
            [DictationState.Processing, DictationState.Recording, DictationState.Processing, DictationState.Success, DictationState.Idle],
            seen);
    }

    // MARK: - Delivery (Swift canceledDictationIsNotCopiedOrPasted, finishedDictationIsCopiedAndPasted)

    [Fact]
    public async Task Canceled_dictation_is_not_copied_or_pasted()
    {
        await library.LoadAsync(TestContext.Current.CancellationToken);

        var delivered = await controller.DeliverTranscriptAsync("private text", autoPaste: true, 1, CancellationToken.None);

        Assert.False(delivered);
        Assert.Empty(delivery.Deliveries);
        Assert.Empty(historyDeliveries);
    }

    [Fact]
    public async Task Finished_dictation_is_copied_then_pasted()
    {
        await StartRecordingAsync();
        Speak();
        var upload = new TaskCompletionSource<string>();
        cloud.Transcribe = (_, _) => upload.Task;
        var stop = controller.StopIfRecordingAsync();

        var delivered = await controller.DeliverTranscriptAsync("hello", autoPaste: true, 1, CancellationToken.None);

        Assert.True(delivered);
        Assert.Equal([("hello", true, (int?)1)], delivery.Deliveries);
        Assert.Equal([("hello", true)], historyDeliveries);
        upload.SetResult("x");
        await stop;
    }
}
