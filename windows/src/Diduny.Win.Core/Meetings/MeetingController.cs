using Diduny.Win.Core.Audio;
using Diduny.Win.Core.Dictation;
using Diduny.Win.Core.Library;
using Diduny.Win.Core.Logging;
using Diduny.Win.Core.Realtime;
using Diduny.Win.Core.Time;

namespace Diduny.Win.Core.Meetings;

/// <summary>Everything <see cref="MeetingController"/> needs. Ports are in <c>MeetingPorts.cs</c> and <c>MeetingAudioPorts.cs</c>.</summary>
public sealed class MeetingControllerDependencies
{
    public required IMeetingAudioSources AudioSources { get; init; }

    public required IPowerEvents Power { get; init; }

    public required IMeetingCloud Cloud { get; init; }

    public required IMeetingTranscriptionQueue Queue { get; init; }

    public required IMeetingDelivery Delivery { get; init; }

    public required IMeetingFeedback Feedback { get; init; }

    public required IMeetingKeyboardHooks Keyboard { get; init; }

    public required IMeetingHost Host { get; init; }

    public required IMeetingSettings Settings { get; init; }

    public required RecordingsLibrary Library { get; init; }

    /// <summary><c>InProgressRecordings\</c> of the app folder.</summary>
    public required InProgressRecordingStore Store { get; init; }

    public required RecoveryStateManager Recovery { get; init; }

    /// <summary>Drives the 100 ms live-text coalescer.</summary>
    public required IDelayScheduler Scheduler { get; init; }

    /// <summary>Posts work to the controller's thread (the UI dispatcher). Default: inline (tests).</summary>
    public Action<Action> Post { get; init; } = action => action();

    /// <summary>The success/error auto-reset. Default: <see cref="Task.Delay(TimeSpan, CancellationToken)"/>.</summary>
    public Func<TimeSpan, CancellationToken, Task> Delay { get; init; } = Task.Delay;

    public IWallClock Clock { get; init; } = SystemWallClock.Instance;

    /// <summary>Chunk rotation, header flushes, silence: elapsed wall time.</summary>
    public IMonotonicClock MonotonicClock { get; init; } = SystemClock.Instance;

    /// <summary>The mixer and file writer queue. Default: a new <see cref="SerialMeetingWorkQueue"/>.</summary>
    public IMeetingWorkQueue? WorkQueue { get; init; }

    public double ChunkDurationSeconds { get; init; } = MeetingChunkWriter.ChunkDurationSeconds;

    /// <summary>Speech in one mixed block, for the silence stop.
    /// OPEN-QUESTION: the Mac uses Silero VAD (on 0.5 / off 0.35); it is not ported (as for dictation), so the
    /// energy detector of <see cref="AudioSpeechDetector"/> stands in. The stop is off by default in v1 (Q2).</summary>
    public Func<float[], bool> IsSpeech { get; init; } = samples => AudioSpeechDetector.DetectSpeech(samples);

    /// <summary>The call detector (spec 11 section 7). Default and null: no detector, nothing holds the silence stop.</summary>
    public ICallActivity? CallActivity { get; init; } = NoCallActivity.Instance;

    /// <summary>The tray "Working on" rows (spec 11 section 9). Default: no-op.</summary>
    public IProcessingBoard ProcessingBoard { get; init; } = NoProcessingBoard.Instance;

    /// <summary>Me / Others labels (spec 11 section 6). Default: returns the input.</summary>
    public IMeetingSpeakerLabeler SpeakerLabeler { get; init; } = PassThroughSpeakerLabeler.Instance;
}

// Port of: AppDelegate+MeetingRecording (Diduny/App/AppDelegate+MeetingRecording.swift): toggleMeetingRecording,
// cancelMeetingPipeline, cancelMeetingRecording, abandonMeetingForRecovery, startMeetingRecording,
// setupMeetingLiveTranscription (cloud branch), stopMeetingLiveTranscription, applyMeetingRealtimeConnectionStatus,
// addMeetingChapter, stopMeetingRecording, setupMeetingEscapeCancelHandler, wireMeetingRecorderStatusMessages,
// handleMeetingStateChange (success and error → idle after 2.0 s); and the meeting part of SleepFlushCoordinator /
// SleepRecordingFlushBridge (AppDelegate.swift).
// Not ported (P6, spec 03 section 7): local engines, own keys, the engine switch during a meeting (the stop plan runs
// on one span), meeting translation (Q4), the meeting prompt, the calendar link, call-based silence hold.
/// <summary>
/// The meeting state machine of spec 03 section 2. Threading: call every public member on one thread with a
/// single-threaded <see cref="SynchronizationContext"/> (the UI thread). Port events from other threads come in
/// through <see cref="MeetingControllerDependencies.Post"/>; the suspend handler runs on the power thread.
/// </summary>
public sealed partial class MeetingController
{
    public static readonly TimeSpan SuccessResetDelay = TimeSpan.FromSeconds(2.0);
    public static readonly TimeSpan ErrorResetDelay = TimeSpan.FromSeconds(2.0);

    /// <summary>The silence countdown shows in the last 3 s.</summary>
    public const double SilenceCountdownSeconds = 3;

    private readonly MeetingControllerDependencies deps;
    private readonly MeetingCaptureSession capture;
    private readonly List<MeetingChapter> chapters = [];
    private RealtimeLink? realtime;
    private CancellationTokenSource? autoResetCts;
    private int generation;
    private Phase phase;
    private bool keepAwakeHeld;
    private volatile bool interruptedBySleep;
    private MeetingEngineTarget target = MeetingEngineTarget.AfterStopOnly(MeetingEngineIds.DidunyCloud);
    private double lastSpeechAt;
    private int? shownCountdown;
    private bool silenceStopEnabled;
    private double silenceStopSeconds;

    public MeetingController(MeetingControllerDependencies dependencies)
    {
        deps = dependencies;
        capture = new MeetingCaptureSession(
            deps.Store,
            deps.AudioSources,
            deps.WorkQueue ?? new SerialMeetingWorkQueue(),
            deps.MonotonicClock,
            deps.Clock,
            deps.ChunkDurationSeconds);
        capture.MixedSamples += OnMixedSamples;
        capture.SourceStatusChanged += (kind, status) => deps.Post(() => ShowSourceStatus(kind, status));
        capture.CaptureFailed += error => deps.Post(() => _ = HandleCaptureFailedAsync());
        deps.Power.Suspending += HandleSuspending;
        deps.Power.Resumed += () => deps.Post(() => _ = HandleResumedAsync());
    }

    private enum Phase
    {
        None,
        Starting,
        Recording,
        Stopping,
    }

    public event Action<MeetingState>? StateChanged;

    public MeetingState State { get; private set; } = MeetingState.Idle;

    /// <summary>The in-progress folder and library row id while a meeting records.</summary>
    public Guid? RecordingId { get; private set; }

    public DateTimeOffset? RecordingStartTime { get; private set; }

    public IReadOnlyList<MeetingChapter> Chapters => chapters;

    public string? LastTranscription { get; private set; }

    /// <summary>Last Stop's plan (diagnostics and tests).</summary>
    public MeetingStopPlan? LastStopPlan { get; private set; }

    /// <summary>The current (or last) meeting shows live text from Diduny Cloud; false = Record only.</summary>
    public bool IsLive => target.IsLive;

    /// <summary>The Ctrl+Alt+B chord is active: a meeting records.</summary>
    public bool IsChapterHotkeyActive => State == MeetingState.Recording && Kind == MeetingKind.Meeting; // P6 S2

    // MARK: - Entry points

    /// <summary>Ctrl+Alt+M, the tile, the tray: idle → start, recording → stop, processing → cancel.</summary>
    public async Task ToggleAsync()
    {
        Log.App.Info($"Meeting toggle, state {Log.Public(State)}");
        if (Kind == MeetingKind.Translation && State is MeetingState.Recording or MeetingState.Processing) // P6 S2
        {
            deps.Feedback.ShowInfo(DictationMessages.StopCurrentRecordingFirst);
            return;
        }

        switch (State)
        {
            case MeetingState.Idle:
                await StartAsync();
                break;
            case MeetingState.Recording:
                await StopAsync();
                break;
            case MeetingState.Processing:
                await CancelAsync(deps.Settings.EscapeCancelSaveAudio);
                break;
            default:
                break;
        }
    }

    /// <summary>Ctrl+Alt+B while recording: "Chapter N" at the current time.</summary>
    public void AddChapter()
    {
        if (State != MeetingState.Recording || RecordingStartTime is not { } start || Kind != MeetingKind.Meeting) // P6 S2
        {
            return;
        }

        var now = deps.Clock.UtcNow;
        var number = chapters.Count + 1;
        chapters.Add(new MeetingChapter
        {
            Id = Guid.NewGuid(),
            TimestampSeconds = (now - start).TotalSeconds,
            Label = "Chapter " + number.ToString(System.Globalization.CultureInfo.InvariantCulture),
            CreatedAt = now,
        });
        deps.Feedback.ShowInfo(MeetingMessages.ChapterAdded(number));
        Log.App.Info($"Meeting chapter {number} added");
    }

    /// <summary>The last Esc press (Esc ×3): cancels, then shows "Recording cancelled (and saved)".</summary>
    public async Task CancelFromEscapeAsync(bool keepAudio)
    {
        await CancelAsync(keepAudio);
        deps.Feedback.ShowInfo(DictationMessages.CancelledMessage(keepAudio));
    }

    /// <summary>An Esc press before the last one: the progress hint.</summary>
    public void ShowEscapeProgress(int pressCount, int requiredPressCount, string keyName)
    {
        if (State == MeetingState.Recording)
        {
            deps.Feedback.ShowInfo(DictationMessages.EscapeCancelRepeatHint(pressCount, requiredPressCount, keyName));
        }
    }

    /// <summary>The start-request form of <see cref="ToggleAsync()"/> (spec 11 section 11.3). Only
    /// <see cref="MeetingKind.Meeting"/> runs here; other kinds are logged and ignored.</summary>
    public async Task ToggleAsync(MeetingStartRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.Kind == MeetingKind.Translation) // P6 S2
        {
            await ToggleTranslationAsync(request);
            return;
        }

        if (request.Kind != MeetingKind.Meeting)
        {
            Log.App.Warning($"Meeting toggle: kind {Log.Public(request.Kind)} is not handled, ignored");
            return;
        }

        await ToggleAsync();
    }

    /// <summary>Starts a meeting from idle (spec 11 section 11.3). Only <see cref="MeetingKind.Meeting"/> runs
    /// here; other kinds are logged and ignored. Not idle: nothing happens.</summary>
    public async Task StartAsync(MeetingStartRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.Kind is not (MeetingKind.Meeting or MeetingKind.Translation)) // P6 S2
        {
            Log.App.Warning($"Meeting start: kind {Log.Public(request.Kind)} is not handled, ignored");
            return;
        }

        if (State != MeetingState.Idle)
        {
            Log.App.Info($"Meeting start request ignored, state {Log.Public(State)}");
            return;
        }

        if (request.Kind == MeetingKind.Translation) // P6 S2
        {
            await StartTranslationAsync(request);
            return;
        }

        await StartAsync();
    }

    // MARK: - Start (spec 03 section 2.1)

    private async Task StartAsync()
    {
        if (deps.Host.IsAnotherRecordingActive)
        {
            Log.App.Warning($"Meeting start: another recording mode is active");
            deps.Feedback.ShowInfo(DictationMessages.StopCurrentRecordingFirst);
            return;
        }

        Kind = MeetingKind.Meeting; // P6 S2

        // v1: Diduny Cloud when signed in and usage allows, else Record only (no live text, nothing after Stop).
        // Resolved before the state change, so the panel opens in the right mode (IsLive).
        var cloud = deps.Cloud.CanOfferCloudTranscription;
        target = cloud && deps.Settings.RealtimeTranscriptionEnabled
            ? MeetingEngineTarget.Live(MeetingEngineIds.DidunyCloud)
            : MeetingEngineTarget.AfterStopOnly(MeetingEngineIds.DidunyCloud);
        var myGeneration = ++generation;
        phase = Phase.Starting;
        SetState(MeetingState.Processing);
        deps.Cloud.PrefetchAccessToken();
        silenceStopEnabled = deps.Settings.SilenceAutoStopEnabled;
        silenceStopSeconds = deps.Settings.SilenceAutoStopSeconds;
        BeginKeepAwake();

        // The socket connects BEFORE capture, so the handshake overlaps the capture start; early audio is buffered.
        var link = target.IsLive ? StartRealtimeSession() : null;

        MeetingCaptureStarted started;
        try
        {
            started = await capture.StartAsync(
                deps.Settings.AudioSource,
                deps.Settings.PreferredDeviceUid,
                (float)deps.Settings.MicGain,
                (float)deps.Settings.SystemGain,
                CancellationToken.None);
        }
        catch (Exception ex)
        {
            Log.App.Error($"Meeting start failed: {Log.Error(ex)}");
            await StopRealtimeAsync(finalize: false);
            EndKeepAwake();
            if (myGeneration == generation && State == MeetingState.Processing)
            {
                phase = Phase.None;
                SetError(new DictationMessage(ex is IOException ? MeetingMessageKeys.FileCreationFailed : MeetingMessageKeys.StartFailed));
            }

            return;
        }

        if (myGeneration != generation || State != MeetingState.Processing)
        {
            Log.App.Warning($"Meeting start: cancelled during start, aborting");
            await StopRealtimeAsync(finalize: false);
            await capture.CancelAsync();
            EndKeepAwake();
            return;
        }

        RecordingId = started.RecordingId;
        RecordingStartTime = deps.Clock.UtcNow;
        lastSpeechAt = deps.MonotonicClock.Now;
        shownCountdown = null;
        chapters.Clear();
        phase = Phase.Recording;
        SetState(MeetingState.Recording);
        if (started.MicrophoneError is not null)
        {
            deps.Feedback.ShowInfo(MeetingMessages.Status(MeetingMessageKeys.MicrophoneUnavailable));
        }

        if (link is not null && link.Connected)
        {
            deps.Feedback.ShowConnectionStatus(RealtimeConnectionStatus.Connected);
        }

        await deps.Library.BeginMeetingRecordingAsync(started.RecordingId, RecordingType.Meeting, RecordingStartTime);
        deps.Keyboard.ActivateEscapeCancel();
        deps.Keyboard.RegisterChapterHotkey();
        deps.Recovery.SaveState(new RecoveryState
        {
            TempFilePath = Path.Combine(started.DirectoryPath, InProgressRecordingStore.ChunkFileName(1)),
            StartTime = RecordingStartTime.Value,
            RecordingType = RecoveryRecordingType.Meeting,
        });
        Log.App.Info($"Meeting start: recording {started.RecordingId}, live={target.IsLive}");
    }

    // MARK: - Stop (spec 03 section 2.2)

    private async Task StopAsync()
    {
        if (Kind == MeetingKind.Translation) // P6 S2
        {
            await StopTranslationAsync();
            return;
        }

        if (State != MeetingState.Recording || RecordingId is not { } recordingId)
        {
            return;
        }

        Log.App.Info($"Meeting stop: BEGIN");
        var pasteTarget = deps.Delivery.ForegroundProcessId();
        DeactivateKeyboard();
        var myGeneration = ++generation;
        phase = Phase.Stopping;
        SetState(MeetingState.Processing);
        deps.Feedback.ShowSilenceCountdown(null);

        var startTime = RecordingStartTime ?? deps.Clock.UtcNow;
        var link = realtime;
        var finalize = await StopRealtimeAsync(finalize: true);
        var stopTime = deps.Clock.UtcNow;
        var duration = Math.Max(0, (stopTime - startTime).TotalSeconds);

        var stopped = await capture.StopAsync();
        if (stopped.StitchedPath is null || stopped.SkippedChunks > 0)
        {
            Log.App.Error($"Meeting stop: {stopped.SkippedChunks} chunks skipped, keeping the folder for recovery");
            await deps.Library.MarkNeedsRecoveryAsync(recordingId, stopTime, duration);
            FinishProcessingWithError(myGeneration, new DictationMessage(MeetingMessageKeys.CaptureFailed));
            return;
        }

        // FLAC, then the row gets the audio (status processing). A failure keeps the folder.
        var audioPath = Compress(stopped.StitchedPath, stopped.TotalFrames);
        if (!await deps.Library.FinalizeInProgressRecordingAsync(recordingId, audioPath, duration, stopTime, ProcessingStatus.Processing))
        {
            Log.App.Error($"Meeting stop: library save failed, keeping the folder for recovery");
            await deps.Library.MarkNeedsRecoveryAsync(recordingId, stopTime, duration);
            FinishProcessingWithError(myGeneration, new DictationMessage(MeetingMessageKeys.CaptureFailed));
            return;
        }

        await deps.Library.AttachTracksAsync(recordingId, stopped.TracksPath);
        if (chapters.Count > 0)
        {
            var saved = chapters.ToList();
            await deps.Library.UpdateAsync(recordingId, r => r with { Chapters = saved });
        }

        try
        {
            await DeliverAsync(recordingId, link, finalize, duration, pasteTarget, myGeneration);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Log.App.Error($"Meeting transcription failed: {Log.Error(ex)}");
            await deps.Library.UpdateStatusAsync(recordingId, ProcessingStatus.Failed, error: ex.GetType().Name);
            CleanupFolder(recordingId);
            FinishProcessingWithError(myGeneration, MeetingMessages.TranscriptionFailed(ex));
            return;
        }

        CleanupFolder(recordingId);
        if (deps.Settings.PlaySoundOnCompletion)
        {
            deps.Feedback.PlayCompletionSound();
        }

        Log.App.Info($"Meeting stop: END");
    }

    private async Task DeliverAsync(Guid recordingId, RealtimeLink? link, RealtimeFinalizeResult finalize, double duration, int? pasteTarget, int myGeneration)
    {
        var live = link?.Transcript;
        var liveText = live?.FinalTranscriptText ?? string.Empty;
        // Windows rule: a reconnect or a dropped pre-connect buffer means the server may have missed audio.
        var liveComplete = link is not null && !link.HadDisconnect && !link.Session.DidDropAudio;
        var accepted = liveComplete && MeetingStopPlan.ShouldAcceptRealtimeTranscript(liveText, duration, finalize.DidReceiveFinishedSignal);
        var canRun = deps.Cloud.CanOfferCloudTranscription;
        var plan = MeetingStopPlan.Plan(
            [new MeetingEngineSpan(target, 0)],
            MeetingEngineIds.DidunyCloud,
            engine => engine == MeetingEngineIds.DidunyCloud && canRun ? new MeetingEngineResolution(engine) : MeetingEngineResolution.None,
            accepted,
            hasLiveText: liveText.Trim().Length > 0);
        LastStopPlan = plan;
        Log.App.Info($"Meeting stop plan: {Log.Public(plan.GetType().Name)}, accepted={accepted}, liveComplete={liveComplete}");

        string? text = null;
        IReadOnlyList<TimedTranscriptSegment>? segments = null;
        string? liveTextToSave = null;
        if (plan is MeetingStopPlan.KeepLiveText && live is not null)
        {
            if (live.HasSpeakers)
            {
                // Cleanup takes plain text and would drop the speakers.
                segments = live.TimedSegments;
                text = TimedTranscriptRenderer.Render(segments, live.PlainText);
            }
            else
            {
                text = await deps.Cloud.CleanAsync(live.PlainText, deps.Settings.FillerWords, CancellationToken.None);
            }
        }
        else if (live is not null)
        {
            live.CommitProvisional();
            var saved = live.FinalTranscriptText;
            liveTextToSave = saved.Length == 0 ? null : saved;
        }

        if (myGeneration != generation || State != MeetingState.Processing)
        {
            Log.App.Warning($"Meeting stop: cancelled during processing, the audio stays");
            await deps.Library.UpdateStatusAsync(recordingId, ProcessingStatus.Unprocessed);
            deps.Recovery.ClearState();
            return;
        }

        if (text is not null)
        {
            var outcome = await deps.Delivery.CopyAndPasteAsync(text, deps.Settings.AutoPaste, pasteTarget, CancellationToken.None);
            Log.Clipboard.Info($"Meeting delivery: {Log.Public(outcome)}");
            LastTranscription = text;
            FinishProcessing(MeetingState.Success);
            await deps.Library.CompleteTranscriptionAsync(
                recordingId,
                ProcessingStatus.Transcribed,
                text,
                segments is { Count: > 0 } ? segments : null,
                TranscriptVersion.VersionKind.Cloud,
                provenance: new GeneratedTranscriptProvenance { Provider = MeetingEngineIds.DidunyCloud },
                provider: "cloud");
        }
        else
        {
            var queued = plan is MeetingStopPlan.WholeRecording
                && deps.Queue.Enqueue(recordingId, QueueJournalEntry.QueueAction.TranscribeDiarize, liveTextToSave);
            if (queued)
            {
                deps.Feedback.ShowInfo(MeetingMessages.TranscribingInBackground);
            }
            else
            {
                await deps.Library.UpdateStatusAsync(recordingId, ProcessingStatus.Unprocessed, text: liveTextToSave);
                if (plan is MeetingStopPlan.SaveOnly)
                {
                    // OPEN-QUESTION: v1 has no local engine; signed out or out of quota the row stays unprocessed.
                    deps.Feedback.ShowNotice(MeetingMessages.NothingCanTranscribe);
                }
            }

            LastTranscription = null;
            FinishProcessing(MeetingState.Success);
        }

        deps.Recovery.ClearState();
    }

    private static string Compress(string stitchedWav, long frames)
    {
        var flac = Path.ChangeExtension(stitchedWav, ".flac");
        try
        {
            FlacWriter.EncodeWav(stitchedWav, flac);
            if (MeetingWav.FrameCount(flac) == frames)
            {
                return flac;
            }
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            Log.App.Warning($"Meeting FLAC failed, keeping the WAV {Log.Error(ex)}");
        }

        return stitchedWav;
    }

    // MARK: - Cancel

    /// <summary>
    /// Esc ×3, toggle while processing. While starting: aborts the start. While recording: keep audio on → the row
    /// gets the audio as unprocessed (a stitch gap or a failed save leaves it needsRecovery with the folder); off →
    /// the folder and the live row are removed. While stopping: the row keeps its audio as unprocessed.
    /// </summary>
    public async Task CancelAsync(bool keepAudio)
    {
        Log.App.Info($"Meeting cancel: phase {Log.Public(phase)}");
        generation += 1;
        var wasRecording = phase == Phase.Recording;
        phase = Phase.None;
        DeactivateKeyboard();
        deps.Feedback.ShowSilenceCountdown(null);
        await StopRealtimeAsync(finalize: false);

        if (wasRecording && RecordingId is { } id)
        {
            var startTime = RecordingStartTime ?? deps.Clock.UtcNow;
            var stopTime = deps.Clock.UtcNow;
            var duration = Math.Max(0, (stopTime - startTime).TotalSeconds);
            if (keepAudio)
            {
                await SaveCancelledAudioAsync(id, stopTime, duration);
            }
            else
            {
                await capture.CancelAsync();
                await deps.Library.DeleteCancelledInProgressAsync(id);
            }
        }

        EndKeepAwake();
        deps.Recovery.ClearState();
        RecordingId = null;
        RecordingStartTime = null;
        SetState(MeetingState.Idle);
    }

    private async Task SaveCancelledAudioAsync(Guid id, DateTimeOffset stopTime, double duration)
    {
        var stopped = await capture.StopAsync();
        if (stopped.StitchedPath is null || stopped.SkippedChunks > 0)
        {
            await deps.Library.MarkNeedsRecoveryAsync(id, stopTime, duration);
            return;
        }

        var audio = Compress(stopped.StitchedPath, stopped.TotalFrames);
        if (!await deps.Library.FinalizeInProgressRecordingAsync(id, audio, duration, stopTime, ProcessingStatus.Unprocessed))
        {
            Log.App.Warning($"Meeting cancel: library save failed, keeping the folder");
            await deps.Library.MarkNeedsRecoveryAsync(id, stopTime, duration);
            return;
        }

        await deps.Library.AttachTracksAsync(id, stopped.TracksPath);
        CleanupFolder(id);
        Log.App.Info($"Meeting cancel: audio saved");
    }

    // MARK: - Capture errors, sleep and wake (spec 03 sections 2.3 and 2.4)

    private void ShowSourceStatus(MeetingSourceKind kind, MeetingSourceStatus status)
    {
        if (State != MeetingState.Recording)
        {
            return;
        }

        var key = (kind, status) switch
        {
            (MeetingSourceKind.System, MeetingSourceStatus.Lost) => MeetingMessageKeys.SystemAudioLost,
            (MeetingSourceKind.System, MeetingSourceStatus.Recovered) => MeetingMessageKeys.SystemAudioRecovered,
            (MeetingSourceKind.Microphone, MeetingSourceStatus.Lost) => MeetingMessageKeys.MicrophoneLost,
            (MeetingSourceKind.Microphone, MeetingSourceStatus.Recovered) => MeetingMessageKeys.MicrophoneRecovered,
            (MeetingSourceKind.Microphone, MeetingSourceStatus.Unavailable) => MeetingMessageKeys.MicrophoneUnavailable,
            _ => null,
        };
        Log.Audio.Info($"Meeting source {Log.Public(kind)}: {Log.Public(status)}");
        if (key is not null)
        {
            deps.Feedback.ShowInfo(MeetingMessages.Status(key));
        }
    }

    private async Task HandleCaptureFailedAsync()
    {
        if (phase != Phase.Recording)
        {
            return;
        }

        await AbandonForRecoveryAsync();
        SetError(new DictationMessage(MeetingMessageKeys.CaptureFailed));
    }

    /// <summary>Power thread, synchronous, at most 2 s: the chunk and the manifest reach the disk.</summary>
    private void HandleSuspending()
    {
        if (!capture.IsRecording)
        {
            return;
        }

        interruptedBySleep = true;
        capture.FlushForSleep();
        EndKeepAwake();
    }

    private async Task HandleResumedAsync()
    {
        if (!interruptedBySleep)
        {
            return;
        }

        interruptedBySleep = false;
        if (phase != Phase.Recording)
        {
            return;
        }

        Log.App.Info($"Meeting: woke after sleep, the meeting ends for recovery");
        deps.Feedback.ShowInfo(MeetingMessages.StoppedBySleep);
        await AbandonForRecoveryAsync();
        SetState(MeetingState.Idle);
    }

    // Port of: abandonMeetingForRecovery
    private async Task AbandonForRecoveryAsync()
    {
        generation += 1;
        phase = Phase.None;
        DeactivateKeyboard();
        deps.Feedback.ShowSilenceCountdown(null);
        await StopRealtimeAsync(finalize: false);
        var startTime = RecordingStartTime;
        var endedAt = deps.Clock.UtcNow;
        if (await capture.ReleaseForRecoveryAsync() is { } id)
        {
            var duration = startTime is { } start ? Math.Max(0, (endedAt - start).TotalSeconds) : 0;
            await deps.Library.MarkNeedsRecoveryAsync(id, endedAt, duration);
        }

        EndKeepAwake();
        deps.Recovery.ClearState();
        RecordingId = null;
        RecordingStartTime = null;
    }

    // MARK: - Audio fan-out (writer queue)

    private void OnMixedSamples(float[] samples)
    {
        if (realtime is { Active: true } link)
        {
            var pcm = new byte[samples.Length * 2];
            for (var i = 0; i < samples.Length; i++)
            {
                System.Buffers.Binary.BinaryPrimitives.WriteInt16LittleEndian(pcm.AsSpan(i * 2), MeetingWav.ToInt16(samples[i]));
            }

            link.Session.SendAudio(pcm);
        }

        var level = AudioLevel.Of(samples);
        var speech = silenceStopEnabled && deps.IsSpeech(samples);
        var now = deps.MonotonicClock.Now;
        deps.Post(() =>
        {
            if (State != MeetingState.Recording)
            {
                return;
            }

            deps.Feedback.ShowLevel(level);
            if (silenceStopEnabled)
            {
                _ = CheckSilenceAsync(speech, now);
            }
        });
    }

    // Port of: the meeting silence auto-stop (spec 03 section 1.6, spec 01 section 1.6 countdown).
    private async Task CheckSilenceAsync(bool speech, double now)
    {
        if (speech)
        {
            lastSpeechAt = now;
        }

        var remaining = silenceStopSeconds - (now - lastSpeechAt);
        if (remaining <= 0)
        {
            Log.App.Info($"Meeting: silence auto-stop");
            await StopAsync();
            return;
        }

        int? countdown = remaining <= SilenceCountdownSeconds ? (int)Math.Ceiling(remaining) : null;
        if (countdown != shownCountdown)
        {
            shownCountdown = countdown;
            deps.Feedback.ShowSilenceCountdown(countdown);
        }
    }

    // MARK: - Realtime session

    private RealtimeLink StartRealtimeSession()
    {
        var link = new RealtimeLink(deps.Cloud.CreateRealtimeSession());
        link.Coalescer = new RealtimeTokenCoalescer(deps.Scheduler, _ => deps.Post(() =>
        {
            if (link.Active && State == MeetingState.Recording)
            {
                deps.Feedback.ShowLiveText(link.Transcript.TimedSegments, link.Transcript.ProvisionalText);
            }
        }));
        link.TokensHandler = tokens =>
        {
            link.Transcript.Process(tokens);
            link.Coalescer.Add(tokens);
        };
        link.BoundaryHandler = _ => link.Transcript.MarkSegmentBoundary();
        link.StatusHandler = status =>
        {
            if (status is RealtimeConnectionStatus.ReconnectingStatus or RealtimeConnectionStatus.FailedStatus)
            {
                link.HadDisconnect = true;
            }

            deps.Post(() => ApplyConnectionStatus(link, status));
        };
        link.Session.TokensReceived += link.TokensHandler;
        link.Session.SegmentBoundaryReceived += link.BoundaryHandler;
        link.Session.StatusChanged += link.StatusHandler;
        realtime = link;
        _ = ConnectRealtimeAsync(link);
        return link;
    }

    private async Task ConnectRealtimeAsync(RealtimeLink link)
    {
        var hints = deps.Settings.SpeechLanguageHints;
        try
        {
            await link.Session.ConnectAsync(new RealtimeSessionOptions
            {
                LanguageHints = hints,
                StrictLanguageHints = hints.Count > 0,
                EnableSpeakerDiarization = true,
            });
            link.Connected = true;
            deps.Post(() => ApplyConnectionStatus(link, RealtimeConnectionStatus.Connected));
            Log.Transcription.Info($"Meeting RT connected");
        }
        catch (Exception ex)
        {
            // The recording goes on; the whole recording is transcribed after Stop.
            Log.Transcription.Warning($"Meeting RT connection failed: {Log.Error(ex)}");
            link.HadDisconnect = true;
            var reason = ex is RealtimeTranscriptionException { Kind: RealtimeErrorKind.UsageLimitExceeded }
                ? RealtimeFailureReason.UsageLimit
                : RealtimeFailureReason.ProxyError;
            deps.Post(() => ApplyConnectionStatus(link, RealtimeConnectionStatus.Failed(reason)));
        }
    }

    // Port of: applyMeetingRealtimeConnectionStatus
    private void ApplyConnectionStatus(RealtimeLink link, RealtimeConnectionStatus status)
    {
        if (!link.Active || realtime != link || State != MeetingState.Recording)
        {
            return;
        }

        deps.Feedback.ShowConnectionStatus(status);
        if (RecordingId is { } id)
        {
            _ = deps.Library.UpdateStatusDetailAsync(id, MeetingMessages.LiveStatusDetail(status));
        }
    }

    // Port of: stopMeetingLiveTranscription(finalizeCloud:). Finalize: profile safe (5 s), then close.
    private async Task<RealtimeFinalizeResult> StopRealtimeAsync(bool finalize)
    {
        var link = realtime;
        realtime = null;
        if (link is null)
        {
            return RealtimeFinalizeResult.Skipped;
        }

        try
        {
            var result = RealtimeFinalizeResult.Skipped;
            if (finalize && link.Connected)
            {
                result = await link.Session.FinalizeAsync(RealtimeFinalizeProfile.Safe);
                link.Coalescer.FlushNow();
            }

            await link.Session.DisconnectAsync();
            Log.Transcription.Info($"Meeting RT stop: finished={result.DidReceiveFinishedSignal}, timedOut={result.TimedOut}");
            return result;
        }
        catch (Exception ex)
        {
            Log.Transcription.Warning($"Meeting RT stop failed: {Log.Error(ex)}");
            return RealtimeFinalizeResult.Skipped;
        }
        finally
        {
            link.Active = false;
            link.Session.TokensReceived -= link.TokensHandler;
            link.Session.SegmentBoundaryReceived -= link.BoundaryHandler;
            link.Session.StatusChanged -= link.StatusHandler;
        }
    }

    // MARK: - State

    private void DeactivateKeyboard()
    {
        deps.Keyboard.UnregisterChapterHotkey();
        deps.Keyboard.DeactivateEscapeCancel();
    }

    private void CleanupFolder(Guid id)
    {
        try
        {
            deps.Store.Cleanup(id);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.App.Warning($"Meeting in-progress cleanup failed: {Log.Error(ex)}");
        }
    }

    private void FinishProcessing(MeetingState state)
    {
        phase = Phase.None;
        RecordingId = null;
        RecordingStartTime = null;
        EndKeepAwake();
        SetState(state);
    }

    private void FinishProcessingWithError(int myGeneration, DictationMessage message)
    {
        deps.Recovery.ClearState();
        if (myGeneration != generation || State != MeetingState.Processing)
        {
            return;
        }

        phase = Phase.None;
        RecordingId = null;
        RecordingStartTime = null;
        EndKeepAwake();
        SetError(message);
    }

    private void SetError(DictationMessage message) => SetState(MeetingState.Error, message);

    // Port of: handleMeetingStateChange (success → idle after 2.0 s, error → idle after 2.0 s).
    private void SetState(MeetingState state, DictationMessage? error = null)
    {
        autoResetCts?.Cancel();
        autoResetCts = null;
        State = state;
        deps.Feedback.ShowState(state, error);
        StateChanged?.Invoke(state);
        var delay = state switch
        {
            MeetingState.Success => SuccessResetDelay,
            MeetingState.Error => ErrorResetDelay,
            _ => (TimeSpan?)null,
        };
        if (delay is { } wait)
        {
            var cts = new CancellationTokenSource();
            autoResetCts = cts;
            _ = AutoResetAsync(state, wait, cts.Token);
        }
    }

    private async Task AutoResetAsync(MeetingState from, TimeSpan wait, CancellationToken cancellationToken)
    {
        try
        {
            await deps.Delay(wait, cancellationToken);
        }
        catch (OperationCanceledException)
        {
            return;
        }

        if (!cancellationToken.IsCancellationRequested && State == from)
        {
            SetState(MeetingState.Idle);
        }
    }

    private void BeginKeepAwake()
    {
        if (!keepAwakeHeld)
        {
            keepAwakeHeld = true;
            deps.Host.BeginKeepAwake();
        }
    }

    private void EndKeepAwake()
    {
        if (keepAwakeHeld)
        {
            keepAwakeHeld = false;
            deps.Host.EndKeepAwake();
        }
    }

    private sealed class RealtimeLink(IMeetingRealtimeSession session)
    {
        public IMeetingRealtimeSession Session { get; } = session;

        public MeetingLiveTranscript Transcript { get; } = new();

        public RealtimeTokenCoalescer Coalescer { get; set; } = null!;

        public Action<IReadOnlyList<RealtimeToken>> TokensHandler { get; set; } = _ => { };

        public Action<RealtimeSegmentBoundary> BoundaryHandler { get; set; } = _ => { };

        public Action<RealtimeConnectionStatus> StatusHandler { get; set; } = _ => { };

        /// <summary>proxy_ready arrived.</summary>
        public volatile bool Connected;

        /// <summary>A reconnect or a failure happened: frames may be missing on the server.</summary>
        public volatile bool HadDisconnect;

        public volatile bool Active = true;
    }
}
