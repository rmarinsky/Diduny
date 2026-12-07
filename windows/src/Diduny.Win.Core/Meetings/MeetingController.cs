using Diduny.Win.Core.Audio;
using Diduny.Win.Core.Dictation;
using Diduny.Win.Core.Dictation.Silence;
using Diduny.Win.Core.Engines;
using Diduny.Win.Core.Engines.Switch;
using Diduny.Win.Core.Library;
using Diduny.Win.Core.Logging;
using Diduny.Win.Core.Meetings.Engine;
using Diduny.Win.Core.Meetings.Translation;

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

    /// <summary>Speech in one mixed block when Silero is missing (<see cref="CreateVad"/> null or failing): the energy
    /// detector of <see cref="AudioSpeechDetector"/>.</summary>
    public Func<float[], bool> IsSpeech { get; init; } = samples => AudioSpeechDetector.DetectSpeech(samples);

    /// <summary>P6 S1: Silero VAD for the silence stop (spec 11 section 8), one per meeting. Null: <see cref="IsSpeech"/>.</summary>
    public Func<ISileroVad?>? CreateVad { get; init; }

    /// <summary>P6 S1: the meeting engines (spec 11 section 1.1). Null: Diduny Cloud only (the P3 rule).</summary>
    public IMeetingEngines? Engines { get; init; }

    /// <summary>P6 S1: the PC runs on battery (the Local segment's warning line). Default: false.</summary>
    public Func<bool> OnBattery { get; init; } = () => false;

    /// <summary>P6 S1: the level pump's period (spec 11 section 3.2).</summary>
    public TimeSpan LevelInterval { get; init; } = TimeSpan.FromMilliseconds(50);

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
// P6 S1 (spec 11 sections 1, 2, 3, 5, 8): the start route, local and own-key engines, the engine switch during a
// meeting (MeetingEngineController, AppDelegate+MeetingEngineSessions.swift), the stop plan over every span, the
// level pump, Silero and the call hold for the silence stop. Meeting translation (S2) is MeetingController.Translation.cs
// on the same engine controller; the prompt (S3) starts meetings through MeetingStartRequest.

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
    private readonly IMeetingEngines engines;
    private MeetingEngineController? engine;
    private MeetingLiveTranscript live = new();
    private CloudMeetingLiveTranscriber? lastCloudSession;
    private CloudMeetingLiveTranscriber? runningCloudSession;
    private CancellationTokenSource? levelPumpCts;
    private MeetingSpeechDetector? speechDetector;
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
    private Task silenceStop = Task.CompletedTask;

    public MeetingController(MeetingControllerDependencies dependencies)
    {
        deps = dependencies;
        engines = deps.Engines ?? new CloudOnlyMeetingEngines(
            () => deps.Cloud.CanOfferCloudTranscription, () => deps.Settings.RealtimeTranscriptionEnabled);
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

    /// <summary>The Stop the silence timer started, to its end (the folder cleanup included); completed when none ran.
    /// The silence stop starts from the audio callback, so nothing else awaits it.</summary>
    public Task SilenceStopCompletion => Volatile.Read(ref silenceStop);

    /// <summary>The current (or last) meeting shows live text; false = Record only.</summary>
    public bool IsLive => engine?.Machine.Running.IsLive ?? target.IsLive;

    /// <summary>The running target of the current (or last) meeting.</summary>
    public MeetingEngineTarget Running => engine?.Machine.Running ?? target;

    /// <summary>The switch machine of the current (or last) meeting (diagnostics and tests).</summary>
    public MeetingSwitchMachine? SwitchMachine => engine?.Machine;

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

        if (State == MeetingState.Idle)
        {
            await StartAsync(request.Segment, request.EngineOverride);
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

        await StartAsync(request.Segment, request.EngineOverride);
    }

    // MARK: - Start (spec 03 section 2.1)

    private async Task StartAsync(MeetingSegment? segment = null, string? engineOverride = null)
    {
        if (deps.Host.IsAnotherRecordingActive)
        {
            Log.App.Warning($"Meeting start: another recording mode is active");
            deps.Feedback.ShowInfo(DictationMessages.StopCurrentRecordingFirst);
            return;
        }

        Kind = MeetingKind.Meeting; // P6 S2

        // Spec 11 section 1.1: the segment's engine; Local not ready refuses; Cloud unavailable → Local if ready,
        // else Record only. Resolved before the state change, so the panel opens in the right mode (IsLive).
        var route = engines.RouteStart(segment, engineOverride);
        if (route.Refusal is { } refusal)
        {
            Log.App.Warning($"Meeting start refused: {Log.Public(refusal)}");
            deps.Feedback.ShowInfo(EngineMessageKeys.ForRefusal(refusal));
            return;
        }

        target = route.Start;
        var myGeneration = ++generation;
        phase = Phase.Starting;
        SetState(MeetingState.Processing);
        deps.Cloud.PrefetchAccessToken();
        silenceStopEnabled = deps.Settings.SilenceAutoStopEnabled;
        silenceStopSeconds = deps.Settings.SilenceAutoStopSeconds;
        BeginKeepAwake();

        // The engine connects BEFORE capture, so the handshake overlaps the capture start; early audio is buffered.
        _ = StartEngine(route);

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
            await StopEngineAsync(finalize: false);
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
            await StopEngineAsync(finalize: false);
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

        if (runningCloudSession is { Connected: true })
        {
            deps.Feedback.ShowConnectionStatus(RealtimeConnectionStatus.Connected);
        }

        if (target.IsLive && target.Engine == MeetingEngineIds.ElevenLabs)
        {
            // AppDelegate+MeetingRecording.swift:482-486: no speaker labels with an own key, said for 3 s.
            deps.Feedback.ShowInfo(new DictationMessage(MeetingEngineKeys.NoSpeakerLabels, TimeSpan.FromSeconds(3)));
        }

        RefreshPanel();
        StartLevelPump();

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
        var confirmed = await StopEngineAsync(finalize: true);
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
            await DeliverAsync(recordingId, confirmed, duration, stopped.TotalFrames, pasteTarget, myGeneration);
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

    // Port of: stopMeetingRecording's plan and enqueueTranscribeMeetingAfterStop (AppDelegate+MeetingRecording.swift,
    // AppDelegate+MeetingEngineSessions.swift ~320-344).
    private async Task DeliverAsync(Guid recordingId, bool finishConfirmed, double duration, long totalFrames, int? pasteTarget, int myGeneration)
    {
        var machine = engine?.Machine;
        var history = machine?.History ?? [new MeetingEngineSpan(target, 0)];
        var afterStopEngine = machine?.AfterStopEngine ?? engines.RecordOnlyEngine;
        var last = history[^1];
        var liveText = live.FinalTranscriptText;
        bool accepted;
        bool liveComplete = true;
        if (last.Target.IsLive && last.Target.Engine == MeetingEngineIds.DidunyCloud)
        {
            // Windows rule (P3): a reconnect or a dropped pre-connect buffer means the server may have missed audio.
            liveComplete = runningCloudSession is { MissedAudio: false };
            accepted = liveComplete && MeetingStopPlan.ShouldAcceptRealtimeTranscript(liveText, duration, finishConfirmed);
        }
        else
        {
            accepted = liveText.Trim().Length > 0;
        }

        var plan = MeetingStopPlan.Plan(
            history,
            afterStopEngine,
            engines.ResolveAfterStop,
            accepted,
            hasLiveText: liveText.Trim().Length > 0,
            audio: new MeetingStopPlan.AudioInfo(engine?.LiveTexts ?? new Dictionary<int, string>(), (int)Math.Min(totalFrames, int.MaxValue)));
        LastStopPlan = plan;
        Log.App.Info($"Meeting stop plan: {Log.Public(plan.GetType().Name)}, spans={history.Count}, accepted={accepted}, liveComplete={liveComplete}");
        var preview = history.LastOrDefault(s => s.Target.IsLive)?.Target.Engine;
        MeetingSegment? endedIn = history.Count > 1 && history[0].Target.Segment != last.Target.Segment ? last.Target.Segment : null;
        deps.Feedback.ShowStopLine(MeetingSwitchText.StopLine(plan, preview, endedIn));

        string? text = null;
        IReadOnlyList<TimedTranscriptSegment>? segments = null;
        string? liveTextToSave = null;
        var keptEngine = MeetingEngineIds.DidunyCloud;
        if (plan is MeetingStopPlan.KeepLiveText keep && liveText.Trim().Length > 0)
        {
            keptEngine = keep.Engine;
            if (live.HasSpeakers)
            {
                // Cleanup takes plain text and would drop the speakers.
                segments = live.TimedSegments;
                text = TimedTranscriptRenderer.Render(segments, live.PlainText);
            }
            else if (keep.Engine == MeetingEngineIds.DidunyCloud)
            {
                text = await deps.Cloud.CleanAsync(live.PlainText, deps.Settings.FillerWords, CancellationToken.None);
            }
            else
            {
                text = live.PlainText;
            }
        }
        else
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
                MeetingEngineIds.IsLocal(keptEngine) ? TranscriptVersion.VersionKind.Local : TranscriptVersion.VersionKind.Cloud,
                provenance: new GeneratedTranscriptProvenance { Provider = keptEngine },
                provider: keptEngine == MeetingEngineIds.DidunyCloud ? "cloud" : keptEngine);
        }
        else
        {
            var queued = AfterStopRequest(plan, liveTextToSave) is { } request && deps.Queue.Enqueue(recordingId, request);
            if (queued)
            {
                deps.Feedback.ShowInfo(MeetingMessages.TranscribingInBackground);
            }
            else
            {
                await deps.Library.UpdateStatusAsync(recordingId, ProcessingStatus.Unprocessed, text: liveTextToSave);
                if (plan is MeetingStopPlan.SaveOnly)
                {
                    deps.Feedback.ShowNotice(MeetingMessages.NothingCanTranscribe);
                }
            }

            LastTranscription = null;
            FinishProcessing(MeetingState.Success);
        }

        deps.Recovery.ClearState();
    }

    /// <summary>The queue job of a plan (spec 11 section 3.3): parts keep the cloud text and send only the rest; a whole
    /// recording goes to its engine (cloud: with speaker labels and the local fall-back on the usage limit).</summary>
    public static MeetingQueueRequest? AfterStopRequest(MeetingStopPlan plan, string? textIfItFails) => plan switch
    {
        MeetingStopPlan.Parts parts => new MeetingQueueRequest(MeetingQueueAction.TranscribeParts)
        {
            EngineOverride = parts.Engine,
            WhisperModelOverride = parts.ModelId,
            Parts = parts.Items,
            TextIfItFails = textIfItFails,
        },
        MeetingStopPlan.WholeRecording whole when MeetingEngineIds.IsLocal(whole.Engine) => new MeetingQueueRequest(MeetingQueueAction.Transcribe)
        {
            EngineOverride = whole.Engine,
            WhisperModelOverride = whole.ModelId,
            TextIfItFails = textIfItFails,
        },
        MeetingStopPlan.WholeRecording whole => new MeetingQueueRequest(MeetingQueueAction.TranscribeDiarize)
        {
            EngineOverride = whole.Engine,
            TextIfItFails = textIfItFails,
            LocalFallbackOnUsageLimit = whole.Engine == MeetingEngineIds.DidunyCloud,
        },
        _ => null,
    };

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
        await StopEngineAsync(finalize: false);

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
        await StopEngineAsync(finalize: false);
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
        if (engine is { } running)
        {
            var pcm = new byte[samples.Length * 2];
            for (var i = 0; i < samples.Length; i++)
            {
                System.Buffers.Binary.BinaryPrimitives.WriteInt16LittleEndian(pcm.AsSpan(i * 2), MeetingWav.ToInt16(samples[i]));
            }

            running.FanOut.Deliver(pcm);
        }

        if (!silenceStopEnabled)
        {
            return;
        }

        var speech = speechDetector?.IsSpeech(samples) ?? deps.IsSpeech(samples);
        var now = deps.MonotonicClock.Now;
        deps.Post(() =>
        {
            if (State == MeetingState.Recording)
            {
                _ = CheckSilenceAsync(speech, now);
            }
        });
    }

    // Port of: the meeting silence auto-stop (spec 03 section 1.6, spec 01 section 1.6 countdown) with the call hold of
    // spec 11 section 8: while a call is active there is no countdown, and a stop that comes due restarts the timer.
    private async Task CheckSilenceAsync(bool speech, double now)
    {
        if (speech)
        {
            lastSpeechAt = now;
        }

        var held = deps.CallActivity?.IsCallActive == true;
        var remaining = silenceStopSeconds - (now - lastSpeechAt);
        if (remaining <= 0)
        {
            if (held)
            {
                lastSpeechAt = now;
                remaining = silenceStopSeconds;
            }
            else
            {
                Log.App.Info($"Meeting: silence auto-stop");
                // Published before the Stop runs: whoever sees its Success state also sees this task.
                var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                Volatile.Write(ref silenceStop, done.Task);
                try
                {
                    await StopAsync();
                }
                finally
                {
                    done.SetResult();
                }

                return;
            }
        }

        int? countdown = !held && remaining <= SilenceCountdownSeconds ? (int)Math.Ceiling(remaining) : null;
        if (countdown != shownCountdown)
        {
            shownCountdown = countdown;
            deps.Feedback.ShowSilenceCountdown(countdown);
        }
    }

    // MARK: - Engines (spec 11 sections 2 and 3)

    /// <summary>A click on a segment of the panel while recording: its engine, or Record only.</summary>
    public void SwitchTo(MeetingSegment segment) =>
        SwitchTo(segment == MeetingSegment.RecordOnly
            ? MeetingEngineTarget.AfterStopOnly(engines.RecordOnlyEngine)
            : MeetingEngineTarget.Live(engines.EngineFor(segment)));

    /// <summary>A pick in the panel's engine menu.</summary>
    public void SwitchTo(MeetingEngineTarget next)
    {
        ArgumentNullException.ThrowIfNull(next);
        if (State != MeetingState.Recording || engine is null)
        {
            return;
        }

        Log.App.Info($"Meeting switch: to {Log.Public(next.Engine)}, live={next.IsLive}");
        engine.Click(next);
    }

    /// <summary>The link of the warning line.</summary>
    public void RunLineAction(MeetingLineAction action)
    {
        switch (action)
        {
            case MeetingLineAction.TryAgain when engine?.Machine.FailedTarget is { } failed:
                SwitchTo(failed);
                break;
            case MeetingLineAction.UseLocal:
                SwitchTo(MeetingSegment.ThisPc);
                break;
            case MeetingLineAction.UseCloud:
                SwitchTo(MeetingSegment.Cloud);
                break;
            default:
                break;
        }
    }

    /// <summary>Redraws the segments, the line and the markers (also on a power-source change).</summary>
    public void RefreshPanel()
    {
        if (engine is not { } running || State != MeetingState.Recording)
        {
            return;
        }

        var machine = running.Machine;
        var localReady = engines.Readiness(MeetingEngineTarget.Live(engines.EngineFor(MeetingSegment.ThisPc))) is null;
        var cloudAvailable = engines.Readiness(MeetingEngineTarget.Live(engines.EngineFor(MeetingSegment.Cloud))) is null;
        var available = new HashSet<MeetingSegment> { MeetingSegment.RecordOnly };
        if (localReady)
        {
            available.Add(MeetingSegment.ThisPc);
        }

        if (cloudAvailable)
        {
            available.Add(MeetingSegment.Cloud);
        }

        if (Kind == MeetingKind.Translation)
        {
            // P6 S2: no segments; the Engine field names the running engine, the line says why a switch failed.
            deps.Feedback.ShowMeetingLine(machine.PendingTarget is null ? MeetingSwitchText.Line(machine, true, deps.OnBattery(), cloudAvailable, localReady) : null);
            return;
        }

        deps.Feedback.ShowAvailableSegments(available);
        deps.Feedback.ShowSegment(machine.Selected.Segment, machine.Selected.Engine, switchable: true);
        var line = machine.PendingTarget is { } pending
            ? new MeetingPanelLine("Live_SwitchConnecting", MeetingSwitchText.Name(pending, machine.Running, false), MeetingLineAction.None)
            : MeetingSwitchText.Line(machine, false, deps.OnBattery(), cloudAvailable, localReady);
        deps.Feedback.ShowMeetingLine(line);
        deps.Feedback.ShowMarkers([.. machine.Markers.Select(m => MeetingSwitchText.Marker(m, false))]);
    }

    /// <summary>The engine controller of this meeting; the task completes when the first engine's connect finished.</summary>
    private Task StartEngine(MeetingStartRoute route)
    {
        live = new MeetingLiveTranscript
        {
            // Spec 11 section 2.1: speaker labels only for Diduny Cloud, or when not live (always in a Translate meeting).
            SpeakerLabels = Kind == MeetingKind.Translation || !route.Start.IsLive || route.Start.Engine == MeetingEngineIds.DidunyCloud,
        };
        lastCloudSession = null;
        runningCloudSession = null;
        speechDetector?.Dispose();
        speechDetector = silenceStopEnabled && deps.CreateVad?.Invoke() is { } vad ? new MeetingSpeechDetector(vad, deps.IsSpeech) : null;
        var environment = new MeetingEngineEnvironment
        {
            Elapsed = () => RecordingStartTime is { } start ? Math.Max(0, (deps.Clock.UtcNow - start).TotalSeconds) : 0,
            Turns = () => live.TimedSegments.Count,
            FinalText = () => live.FinalTranscriptText,
            Readiness = engines.Readiness,
            MakeSession = MakeSession,
            ApplyTokens = ApplyTokens,
            ApplyStatus = ApplyConnectionStatus,
            ApplyError = error => Log.Transcription.Warning($"Meeting engine error: {Log.Error(error)}"),
            CloseTurn = () =>
            {
                live.CommitProvisional();
                live.MarkSegmentBoundary();
                translationBackfill.Reset(); // P6 S2
                ShowLiveText();
            },
            DidCut = DidCut,
            CommitPair = CommitTranslationPair, // P6 S2
            DidChange = _ => RefreshPanel(),
            Post = deps.Post,
            Delay = deps.Delay,
        };
        var controller = engine = new MeetingEngineController(route.Start, route.AfterStopEngine, environment);
        if (!route.Start.IsLive)
        {
            return Task.CompletedTask;
        }

        var connect = controller.BeginInitial();
        runningCloudSession = lastCloudSession;
        return connect;
    }

    private IEngineSession? MakeSession(MeetingEngineTarget next, MeetingSessionCallbacks callbacks)
    {
        if (next.Engine == MeetingEngineIds.DidunyCloud && Kind == MeetingKind.Translation && TranslationPair is not null) // P6 S2
        {
            lastCloudSession = MakeTranslationSession(callbacks);
            return lastCloudSession;
        }

        if (next.Engine == MeetingEngineIds.DidunyCloud)
        {
            var hints = deps.Settings.SpeechLanguageHints;
            var options = new RealtimeSessionOptions
            {
                LanguageHints = hints,
                StrictLanguageHints = hints.Count > 0,
                EnableSpeakerDiarization = true,
            };
            lastCloudSession = new CloudMeetingLiveTranscriber(deps.Cloud.CreateRealtimeSession(), options, deps.Scheduler, callbacks);
            return lastCloudSession;
        }

        return engines.CreateLive(next.Engine) is { } transcriber
            ? new LiveTranscriberSession(transcriber, new EngineRequest(null, false, null), callbacks)
            : null;
    }

    private void DidCut(MeetingEngineTarget next)
    {
        runningCloudSession = next.IsLive && next.Engine == MeetingEngineIds.DidunyCloud ? lastCloudSession : null;
        Log.App.Info($"Meeting switch: now {Log.Public(next.Engine)}, live={next.IsLive}");
        if (Kind == MeetingKind.Translation && TranslationPair is { } pair) // P6 S2: the live turns or the calm box
        {
            deps.Feedback.ShowTranslateMeeting(new TranslateMeetingSession(pair, next.Engine, next.IsLive));
            ShowTranslateTurns();
        }
    }

    private void ApplyTokens(IReadOnlyList<CoalescedTranscriptEvent> events)
    {
        if (Kind == MeetingKind.Translation) // P6 S2
        {
            ApplyTranslationTokens(events);
            return;
        }

        foreach (var item in events)
        {
            switch (item)
            {
                case CoalescedTranscriptEvent.Tokens tokens:
                    live.Process(tokens.Items);
                    break;
                case CoalescedTranscriptEvent.SegmentBoundary:
                    live.MarkSegmentBoundary();
                    break;
                default:
                    break;
            }
        }

        ShowLiveText();
    }

    private void ShowLiveText()
    {
        if (State == MeetingState.Recording && Kind == MeetingKind.Meeting) // P6 S2: a Translate meeting shows its turns
        {
            deps.Feedback.ShowLiveText(live.TimedSegments, live.ProvisionalText);
        }
    }

    // Port of: applyMeetingRealtimeConnectionStatus
    private void ApplyConnectionStatus(RealtimeConnectionStatus status)
    {
        if (State != MeetingState.Recording)
        {
            return;
        }

        deps.Feedback.ShowConnectionStatus(status);
        if (RecordingId is { } id)
        {
            _ = deps.Library.UpdateStatusDetailAsync(id, MeetingMessages.LiveStatusDetail(status));
        }
    }

    private void StartLevelPump()
    {
        levelPumpCts?.Cancel();
        if (engine is not { } running)
        {
            return;
        }

        var cts = levelPumpCts = new CancellationTokenSource();
        _ = MeetingAudioFanOut.RunLevelPumpAsync(
            running.FanOut,
            deps.LevelInterval,
            level => deps.Post(() =>
            {
                if (State == MeetingState.Recording)
                {
                    deps.Feedback.ShowLevel(level);
                }
            }),
            deps.Delay,
            cts.Token);
    }

    // Port of: stopMeetingLiveTranscription(finalizeCloud:). Finalize: the tails land, then the current engine finishes
    // (Diduny Cloud: profile safe). True when the engine confirmed the end.
    private async Task<bool> StopEngineAsync(bool finalize)
    {
        levelPumpCts?.Cancel();
        levelPumpCts = null;
        var running = engine;
        if (running is null)
        {
            return true;
        }

        try
        {
            return await running.ShutdownAsync(finalize);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Log.Transcription.Warning($"Meeting engine stop failed: {Log.Error(ex)}");
            return false;
        }
        finally
        {
            speechDetector?.Dispose();
            speechDetector = null;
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
}
