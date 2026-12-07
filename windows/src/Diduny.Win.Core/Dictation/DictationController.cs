using Diduny.Win.Core.Dictation.Output;
using Diduny.Win.Core.Dictation.Silence;
using Diduny.Win.Core.Engines;
using Diduny.Win.Core.Library;
using Diduny.Win.Core.Logging;
using Diduny.Win.Core.Meetings;
using Diduny.Win.Core.Net;
using Diduny.Win.Core.Realtime;
using Diduny.Win.Core.Time;

namespace Diduny.Win.Core.Dictation;

/// <summary>Everything <see cref="DictationController"/> needs. Ports are in <c>DictationPorts.cs</c>.</summary>
public sealed class DictationControllerDependencies
{
    public required IMicrophoneSource Microphone { get; init; }

    public required IDictationDelivery Delivery { get; init; }

    public required IDictationFeedback Feedback { get; init; }

    public required IDictationKeyboardHooks Keyboard { get; init; }

    public required IDictationHost Host { get; init; }

    public required IDictationSettings Settings { get; init; }

    public required IDictationCloud Cloud { get; init; }

    public required RecordingsLibrary Library { get; init; }

    public required RecoveryStateManager Recovery { get; init; }

    /// <summary>Posts work to the controller's thread (the UI dispatcher). Events from the audio thread and the
    /// socket come through it. Default: runs inline (tests).</summary>
    public Action<Action> Post { get; init; } = action => action();

    /// <summary>Drives the 100 ms live-text coalescer.</summary>
    public required IDelayScheduler Scheduler { get; init; }

    /// <summary>The 80 ms submit wait and the success/error auto-reset. Default: <see cref="Task.Delay(TimeSpan, CancellationToken)"/>.</summary>
    public Func<TimeSpan, CancellationToken, Task> Delay { get; init; } = Task.Delay;

    public IWallClock Clock { get; init; } = SystemWallClock.Instance;

    /// <summary>The no-speech cancel threshold (480,000 bytes = 15 s).</summary>
    public int NoSpeechGateBytes { get; init; } = PreConnectAudioBuffer.DefaultMaxBytes;

    /// <summary>Dictation (default) or voice translation.</summary>
    public DictationMode Mode { get; init; } = DictationMode.Voice;

    /// <summary>The target and the hints of a voice translation. Required for <see cref="DictationMode.Translation"/>.</summary>
    public IVoiceTranslationSettings? Translation { get; init; }

    /// <summary>P5 S2: "Stop after silence" (spec 10 section 2). Default: no monitor.</summary>
    public ISilenceMonitorFactory SilenceMonitors { get; init; } = NoSilenceMonitors.Instance;

    /// <summary>P5 S4, Mac <c>ClipboardHistoryService.recordDelivery</c>: one clipboard history entry for the delivered
    /// text; the flag says it was pasted. Default: nothing.</summary>
    public Action<string, bool> RecordDelivery { get; init; } = (_, _) => { };

    // P5 S1: engine routing (spec 10 §8.4). Null: Diduny Cloud only, as in v1.
    public IDictationEngines? Engines { get; init; }

    /// <summary>P5 S3: the live panel's engine switch, output picker and spoken translation commands. Only a recording
    /// that starts on Diduny Cloud gets one. Default: none.</summary>
    public IDictationLiveOptions LiveOptions { get; init; } = NoDictationLiveOptions.Instance;
}

// Port of: the voice dictation flow of AppDelegate+Recording (Diduny/App/AppDelegate+Recording.swift):
// toggleRecording/performToggleRecording, startRecordingIfIdle, stopRecordingIfRecording,
// honorVoiceStopRequestedDuringStart, startRecording/beginVoiceRecording, stopRecording, cancelRecording,
// deliverVoiceTranscript, submitAfterPasteIfRequested, setupVoiceRealtimeTranscriptionIfNeeded (cloud branch),
// speechGatedAudioDelivery, stopVoiceRealtimeSession, startOptimisticRealtimeCleanup, cleanRealtimeResultText,
// handleRecordingStateChange (success 1.5 s, error 2.0 s), stopActiveRecordingFromFeedback (voice part), and the
// ForceSubmitService armed flag.
// With DictationMode.Translation it is the port of AppDelegate+TranslationRecording (Diduny/App/AppDelegate+TranslationRecording.swift):
// toggleTranslationRecording, startTranslationRecording(targetLanguage:), stopTranslationRecording,
// cancelTranslationRecording, setupRealtimeTranslationIfNeeded (cloud branch), stopTranslationRealtimeSession and
// handleTranslationStateChange (success 1.5 s, error 2.0 s). Each mode is its own controller with its own state, as the
// Mac keeps recordingState and translationRecordingState apart; IDictationHost.IsAnotherModeActive (canStartRecording)
// keeps one recording at a time.
// Not ported for translation (P5, spec 02 section 7): own engines and ByokTranslationStep, local Whisper translation,
// the engine switch, the output picker and spoken translation commands.
// Stop after silence (P5, spec 10 section 2): startDictationSilenceMonitor/stopDictationSilenceMonitor
// (Diduny/App/AppDelegate+SilenceAutoStop.swift), each mode with its own setting.
// Own engines (P5 S1, spec 10 §8–9): Whisper and ElevenLabs at Start, the "cloud limit → local model" fall-back.
// The live panel (P5 S3, spec 10 §10–11): engine switch, output picker and spoken translation commands, through
// IDictationLiveSession, for a recording that starts on Diduny Cloud.
// Not ported: Parakeet and Apple Speech, onboarding's forced first save (requireSavedSetupRecording), analytics and
// diagnostics events.
/// <summary>
/// The dictation state machine of spec 01 section 2. Threading: call every public member on one thread with a
/// single-threaded <see cref="SynchronizationContext"/> (the UI thread); the controller's awaits resume there.
/// Port events from other threads come in through <see cref="DictationControllerDependencies.Post"/>.
/// </summary>
public sealed class DictationController
{
    /// <summary>Optimistic and final cleanup timeout on the realtime path.</summary>
    public static readonly TimeSpan RealtimeCleanupTimeout = TimeSpan.FromSeconds(1.0);

    public static readonly TimeSpan SuccessResetDelay = TimeSpan.FromSeconds(1.5);

    public static readonly TimeSpan ErrorResetDelay = TimeSpan.FromSeconds(2.0);

    private readonly DictationControllerDependencies deps;
    // Read on the audio thread (AudioChunk); written on the controller's thread.
    private volatile DictationCapturePipeline? pipeline;
    private volatile ISilenceMonitor? silence;
    private RealtimeLink? realtime;
    private IDictationLiveSession? live;
    private CancellationTokenSource? pipelineCts;
    private CancellationTokenSource? autoResetCts;
    private RecordingDeviceInfo? currentDevice;
    private bool isStarting;
    private bool microphoneRunning;
    private bool keepAwakeHeld;
    private bool forceSubmitActive;
    private int stopGeneration;
    private IReadOnlyList<string> activeTranslationHints = [];
    private DictationEngineSession? ownEngineSession;

    public DictationController(DictationControllerDependencies dependencies)
    {
        deps = dependencies;
        deps.Microphone.AudioChunk += chunk =>
        {
            pipeline?.Append(chunk);
            silence?.Append(chunk);
        };
        deps.Microphone.LevelChanged += level => deps.Post(() =>
        {
            if (State == DictationState.Recording)
            {
                deps.Feedback.ShowLevel(level);
            }
        });
        deps.Microphone.DeviceLost += () => deps.Post(() =>
        {
            if (State == DictationState.Recording)
            {
                Log.Audio.Warning($"Dictation: recording device lost");
                deps.Feedback.ShowInfo(DictationMessages.MicrophoneDisconnected);
            }
        });
    }

    public event Action<DictationState>? StateChanged;

    public DictationState State { get; private set; } = DictationState.Idle;

    /// <summary>Set while recording; null before the recorder confirmed the start.</summary>
    public DateTimeOffset? RecordingStartTime { get; private set; }

    public string? LastTranscription { get; private set; }

    /// <summary>A stop arrived while the start was in flight; it runs once the recording begins.</summary>
    public bool StopRequestedDuringStart { get; private set; }

    public bool IsForceSubmitArmed { get; private set; }

    public DictationMode Mode => deps.Mode;

    /// <summary>Translation: the target of the current (or last) recording (Swift <c>activeTranslationTargetLanguage</c>).</summary>
    public string? TranslationTargetLanguage { get; private set; }

    private bool IsTranslation => deps.Mode == DictationMode.Translation;

    // MARK: - Entry points

    /// <summary>Tile, tray, hands-free double tap: idle → start, recording → stop, processing → cancel.</summary>
    /// <param name="translationTarget">Translation: the Translate tile's "Translate into" for this recording; null reads
    /// Settings.</param>
    public async Task ToggleAsync(string? translationTarget = null)
    {
        Log.App.Info($"{Log.Public(Mode)} toggle, state {Log.Public(State)}");
        switch (State)
        {
            case DictationState.Idle:
                await StartAsync(translationTarget);
                break;
            case DictationState.Recording:
                await StopAsync();
                break;
            case DictationState.Processing:
                await CancelAsync();
                break;
            default:
                break;
        }
    }

    /// <summary>Hold start (after the hold delay).</summary>
    public async Task StartIfIdleAsync()
    {
        if (State != DictationState.Idle)
        {
            Log.App.Info($"StartIfIdle: not idle, ignoring");
            return;
        }

        await StartAsync();
    }

    /// <summary>Hold release, Force submit, silence. A stop during the start is kept and runs after it.</summary>
    public async Task StopIfRecordingAsync()
    {
        if (isStarting || (State == DictationState.Processing && RecordingStartTime is null))
        {
            Log.App.Info($"StopIfRecording: start in flight, stopping once recording begins");
            StopRequestedDuringStart = true;
            return;
        }

        if (State != DictationState.Recording)
        {
            Log.App.Info($"StopIfRecording: not recording, ignoring");
            return;
        }

        await StopAsync();
    }

    /// <summary>The Stop button of the live panel: recording → stop; still starting → cancel.</summary>
    public async Task StopFromPanelAsync()
    {
        if (State == DictationState.Recording)
        {
            await StopAsync();
        }
        else if (State == DictationState.Processing && RecordingStartTime is null)
        {
            await CancelAsync();
        }
    }

    /// <summary>The last Esc press (Esc ×N). Cancels, then shows "Recording cancelled (and saved)".</summary>
    public async Task CancelFromEscapeAsync(bool keepAudio)
    {
        await CancelAsync();
        deps.Feedback.ShowInfo(DictationMessages.CancelledMessage(keepAudio));
    }

    /// <summary>An Esc press before the last one: the progress hint.</summary>
    public void ShowEscapeProgress(int pressCount, int requiredPressCount, string keyName)
    {
        if (State == DictationState.Recording)
        {
            deps.Feedback.ShowInfo(DictationMessages.EscapeCancelRepeatHint(pressCount, requiredPressCount, keyName));
        }
    }

    /// <summary>Ctrl+Enter while recording: arms the submit. False when Force submit is not active or already armed.</summary>
    public bool ArmForceSubmit()
    {
        if (!forceSubmitActive || IsForceSubmitArmed)
        {
            return false;
        }

        IsForceSubmitArmed = true;
        return true;
    }

    /// <summary>Ctrl+Enter: arm, then stop (Swift ForceSubmitService.trigger → stopRecordingIfRecording).</summary>
    public async Task ForceSubmitAsync()
    {
        if (ArmForceSubmit())
        {
            await StopIfRecordingAsync();
        }
    }

    /// <summary>Runs a stop that was requested while the start was still in flight.</summary>
    public async Task<bool> HonorStopRequestedDuringStartAsync(Func<Task>? stop = null)
    {
        if (!StopRequestedDuringStart)
        {
            return false;
        }

        StopRequestedDuringStart = false;
        await (stop ?? StopIfRecordingAsync)();
        return true;
    }

    // MARK: - Start

    private async Task StartAsync(string? translationTarget = null)
    {
        StopRequestedDuringStart = false;
        isStarting = true;
        try
        {
            await BeginRecordingAsync(translationTarget);
        }
        finally
        {
            isStarting = false;
        }

        await HonorStopRequestedDuringStartAsync();
    }

    private async Task BeginRecordingAsync(string? translationTarget)
    {
        Log.App.Info($"{Log.Public(Mode)} start: BEGIN");
        if (deps.Host.IsRestartingForUpdate)
        {
            Log.App.Info($"Dictation start: restarting for an update");
            return;
        }

        if (deps.Host.IsAnotherModeActive)
        {
            Log.App.Warning($"Dictation start: another recording mode is active");
            deps.Feedback.ShowInfo(DictationMessages.StopCurrentRecordingFirst);
            return;
        }

        deps.Cloud.PrefetchAccessToken();

        // OPEN-QUESTION: v1 is cloud only. The Mac routes a signed-out user to the local engine and, without a model,
        // shows "Sign in to use Diduny Cloud, or download a local model in Settings."; Windows refuses the start.
        if (deps.Engines is null && !deps.Cloud.IsSignedIn)
        {
            Log.App.Warning($"Dictation start: not signed in");
            SetError(new DictationMessage(DictationMessageKeys.SignInRequired));
            return;
        }

        if (IsTranslation)
        {
            // The target is never rewritten; the pair only adds its languages to the speech hints.
            var translation = deps.Translation ?? throw new InvalidOperationException("Translation settings are required");
            TranslationTargetLanguage = translationTarget ?? translation.TargetLanguage;
            activeTranslationHints = translation.LanguageHints;
            Log.App.Info($"Translation start: target {Log.Public(TranslationTargetLanguage)}, hints {activeTranslationHints.Count}");
        }

        // P5 S1: the engine of this recording (call site 1 of the engine port).
        ownEngineSession = null;
        if (deps.Engines is { } engines)
        {
            var routed = engines.Start(deps.Cloud.IsSignedIn, IsTranslation ? TranslationTargetLanguage : null, (committed, provisional) => deps.Post(() =>
            {
                if (State == DictationState.Recording)
                {
                    deps.Feedback.ShowLiveText(committed, provisional);
                }
            }));
            if (routed.Refusal is { } refusal)
            {
                SetError(EngineMessageKeys.ForRefusal(refusal));
                return;
            }

            ownEngineSession = routed.Session;
            _ = ownEngineSession?.StartAsync(CancellationToken.None);
        }

        var cts = new CancellationTokenSource();
        pipelineCts = cts;
        BeginKeepAwake();
        SetState(DictationState.Processing);

        // The pipe and the realtime session exist BEFORE the recorder starts; the socket connects in the background.
        RealtimeLink? link = null;
        // An own engine (S1) takes the audio itself; a recording on Diduny Cloud goes through the realtime link and the
        // live session (S3), which can move the rest of it to another engine.
        var own = ownEngineSession;
        IDictationLiveSession? liveSession = null;
        var capture = new DictationCapturePipeline(
            deps.Recovery.MakeRecordingPath(),
            own is not null
                ? own.Append
                : chunk =>
                {
                    if (liveSession is { } session)
                    {
                        session.Deliver(chunk);
                    }
                    else
                    {
                        link?.Session.SendAudio(chunk);
                    }
                },
            () => deps.Post(() => _ = HandleNoSpeechAsync()),
            deps.NoSpeechGateBytes);
        pipeline = capture;
        if (own is null)
        {
            link = StartRealtimeSession();
            live = liveSession = deps.LiveOptions.Begin(new DictationLiveStart(
                deps.Mode,
                IsTranslation ? TranslationTargetLanguage : null,
                chunk => link?.Session.SendAudio(chunk),
                () => StopRealtimeSessionAsync(finalize: true, microphoneTail: null),
                () => StopRealtimeSessionAsync(finalize: false, microphoneTail: null),
                RealtimeOptions(),
                IsTranslation ? activeTranslationHints : deps.Settings.SpeechLanguageHints,
                deps.Feedback.ShowLiveText,
                deps.Feedback.ShowConnectionStatus));
        }

        StartSilenceMonitor();

        MicrophoneStartResult started;
        try
        {
            started = await deps.Microphone.StartAsync(deps.Settings.PreferredDeviceUid, cts.Token);
        }
        catch (OperationCanceledException)
        {
            // Cancelled while the engine was starting; the canceller owns the state.
            Log.App.Info($"Dictation start: cancelled during audio start");
            await AbortStartAsync(capture);
            return;
        }
        catch (Exception ex)
        {
            Log.App.Error($"Dictation start failed: {Log.Error(ex)}");
            await AbortStartAsync(capture);
            SetError(ex is MicrophoneAccessDeniedException or NoMicrophoneException
                ? DictationMessages.ForError(ex)
                : new DictationMessage(DictationMessageKeys.AudioDeviceError));
            return;
        }

        microphoneRunning = true;
        if (State != DictationState.Processing || pipeline != capture)
        {
            Log.App.Warning($"Dictation start: state changed during start, aborting");
            deps.Microphone.Cancel();
            microphoneRunning = false;
            await AbortStartAsync(capture);
            return;
        }

        currentDevice = started.Device;
        if (started.UsedFallback)
        {
            Log.App.Warning($"Dictation start: preferred microphone unavailable, using a fallback");
            deps.Feedback.ShowWarning(new DictationMessage(DictationMessageKeys.MicrophoneFallback, null, [started.Device.Name]));
            if (started.FallbackIsSystemDefault)
            {
                deps.Settings.PreferredDeviceUid = null;
            }
        }

        RecordingStartTime = deps.Clock.UtcNow;
        SetState(DictationState.Recording);

        deps.Keyboard.ActivateEscapeCancel();
        IsForceSubmitArmed = false;
        forceSubmitActive = true;
        deps.Keyboard.ActivateForceSubmit();

        deps.Recovery.SaveState(new RecoveryState
        {
            TempFilePath = capture.WavPath,
            StartTime = deps.Clock.UtcNow,
            RecordingType = IsTranslation ? RecoveryRecordingType.Translation : RecoveryRecordingType.Voice,
            TranslationTargetLanguage = IsTranslation ? TranslationTargetLanguage : null,
            TranslationLanguageHints = IsTranslation ? activeTranslationHints : null,
        });
        Log.App.Info($"Dictation start: recording");
    }

    private async Task AbortStartAsync(DictationCapturePipeline capture)
    {
        if (pipeline == capture)
        {
            pipeline = null;
        }

        capture.Discard();
        StopSilenceMonitor();
        var liveSession = live;
        live = null;
        if (liveSession is not null)
        {
            await liveSession.CancelAsync();
        }

        await StopRealtimeSessionAsync(finalize: false, microphoneTail: null);
        EndKeepAwake();
    }

    // MARK: - Stop

    private async Task StopAsync()
    {
        Log.App.Info($"Dictation stop: BEGIN");
        // Paste only into the app that was in front when the person pressed Stop.
        var pasteTarget = deps.Delivery.ForegroundProcessId();
        DeactivateKeyboard(disarm: false);

        var startTime = RecordingStartTime;
        var stopTime = deps.Clock.UtcNow;
        var generation = ++stopGeneration;
        var cts = new CancellationTokenSource();
        pipelineCts = cts;
        var ct = cts.Token;
        SetState(DictationState.Processing);

        var capture = pipeline;
        pipeline = null;
        var sourceDevice = currentDevice;
        var recordingId = Guid.NewGuid();
        var duration = startTime is { } start ? Math.Max(0, (stopTime - start).TotalSeconds) : 0;

        var microphoneStop = StopMicrophoneAsync();
        var liveSession = live;
        live = null;
        var realtimeStop = liveSession is not null
            ? liveSession.StopEnginesAsync(() => StopRealtimeSessionAsync(finalize: true, microphoneTail: microphoneStop))
            : StopRealtimeSessionAsync(finalize: true, microphoneTail: microphoneStop);
        byte[]? audio = null;
        try
        {
            await microphoneStop;
            var samples = capture?.CloseAndRead() ?? [];
            audio = DictationCapturePipeline.EncodeFlac(samples);
            Log.App.Info($"Dictation stop: {samples.Length} samples captured");

            var realtimeResult = await realtimeStop;
            var liveResult = liveSession is not null ? await liveSession.ResultAsync(realtimeResult, samples, ct) : null;
            var liveUsedOwnEngine = liveResult?.OwnEngine ?? false;
            realtimeResult = liveResult?.Realtime ?? realtimeResult;
            string cleaned;
            var startEngine = ownEngineSession;
            ownEngineSession = null;
            string? ownEngineId = startEngine?.EngineId;
            if (startEngine is not null && capture is not null)
            {
                // P5 S1: own engines: no server cleanup, the local lexicon pass only (spec 10 §9.6).
                cleaned = deps.Cloud.LocalLexiconPostprocess(await startEngine.FinishAsync(capture.WavPath, ct));
            }
            else if (liveResult?.SwitchedText is { } switchedText)
            {
                // An output picked during the recording, or a spoken command: no server cleanup after an own engine.
                cleaned = liveUsedOwnEngine
                    ? deps.Cloud.LocalLexiconPostprocess(switchedText)
                    : await deps.Cloud.CleanAsync(switchedText, deps.Settings.FillerWords, TranscriptCleanupService.DefaultTimeout, ct);
            }
            else if (realtimeResult.Text.Length > 0)
            {
                Log.App.Info($"Dictation stop: realtime text ({realtimeResult.Text.Length} chars)");
                cleaned = liveUsedOwnEngine
                    ? deps.Cloud.LocalLexiconPostprocess(realtimeResult.Text)
                    : await CleanRealtimeResultTextAsync(realtimeResult.Text, realtimeResult, ct);
            }
            else
            {
                // Swift CloudTranscriptionService.ensureSpeechDetected: no speech, no request. After a switch to an own
                // engine the audio never goes to Diduny Cloud (Swift dictationSwitchUsedOwnEngine).
                if (liveUsedOwnEngine || !AudioSpeechDetector.HasSpeech(samples))
                {
                    throw new EmptyTranscriptionException();
                }

                try
                {
                    if (IsTranslation)
                    {
                        var raw = await deps.Cloud.TranslateAsync(audio, TranslationTargetLanguage!, activeTranslationHints, ct);
                        Log.App.Info($"Translation stop: HTTP cloud translation ({raw.Length} chars)");
                        // The translate config carries no filler words: the full clean runs (3 s).
                        cleaned = await deps.Cloud.CleanAsync(raw, deps.Settings.FillerWords, TranscriptCleanupService.DefaultTimeout, ct);
                    }
                    else
                    {
                        var raw = await deps.Cloud.TranscribeAsync(audio, deps.Settings.FillerWords, deps.Settings.SpeechLanguageHints, ct);
                        Log.App.Info($"Dictation stop: HTTP transcription ({raw.Length} chars)");
                        // POST /transcriptions already removed stutters and filler words; only the local lexicon is left.
                        cleaned = deps.Cloud.LocalLexiconPostprocess(raw);
                    }
                }
                catch (UsageLimitExceededException) when (deps.Engines is { CanFallBackToLocal: true } engines && capture is not null)
                {
                    // P5 S1: cloud limit → the selected local Whisper model (spec 10 §9.7, call site 3).
                    Log.App.Info($"Dictation stop: cloud limit, switching to the local model");
                    deps.Feedback.ShowInfo(new DictationMessage(EngineMessageKeys.CloudLimitSwitching, EngineMessageKeys.CloudLimitSwitchingDuration));
                    ownEngineId = MeetingEngineIds.Whisper;
                    cleaned = deps.Cloud.LocalLexiconPostprocess(
                        await engines.TranscribeLocallyAsync(capture.WavPath, IsTranslation ? TranslationTargetLanguage : null, deps.Cloud.IsSignedIn, ct));
                }
            }

            // Spoken commands run only on original-language dictation; a translation turns "; " into ", ".
            // P5 S1: spoken commands run only on Diduny Cloud (spec 10 §5.1). P5 S3: and only when the pasted text is the
            // spoken words of a recording that stayed on Diduny Cloud.
            var spokenOnCloud = ownEngineId is null && (liveResult is null || (liveResult.ProducedOriginal && !liveUsedOwnEngine));
            var output = IsTranslation
                ? TranscriptCleanupService.ReplaceSemicolonsWithCommas(cleaned)
                : spokenOnCloud ? SpokenCommandProcessor.Apply(cleaned) : cleaned;
            var text = MessageFormatting.RequireNonempty(
                MessageFormatting.PreparedMessageText(output, isMessage: true, deps.Settings.MessageFormattingMode));

            if (!await DeliverTranscriptAsync(text, deps.Settings.AutoPaste, pasteTarget, ct))
            {
                return;
            }

            if (State != DictationState.Processing || generation != stopGeneration)
            {
                Log.App.Warning($"Dictation stop: state changed during processing, dropping result");
                return;
            }

            await deps.Library.AddAsync(audio, new NewRecording
            {
                Id = recordingId,
                Type = LibraryType,
                DurationSeconds = duration,
                TranscriptionText = text,
                SourceDevice = sourceDevice,
                TranslationTargetLanguageCode = LibraryTargetLanguage,
                CreatedAt = startTime,
                GeneratedTranscriptProvenance = ownEngineId is null ? null : new GeneratedTranscriptProvenance { Provider = ownEngineId },
            });

            LastTranscription = text;
            deps.Feedback.ShowWarning(null);
            RecordingStartTime = null;
            SetState(DictationState.Success, resultText: text);
            if (deps.Settings.PlaySoundOnCompletion)
            {
                deps.Feedback.PlayCompletionSound();
            }

            deps.Recovery.ClearState();
            capture?.DeleteWav();
            Log.App.Info($"Dictation stop: SUCCESS");
        }
        catch (OperationCanceledException)
        {
            await SettleAsync(realtimeStop);
            Log.App.Info($"Dictation stop: cancelled");
            if (generation == stopGeneration && State == DictationState.Processing)
            {
                RecordingStartTime = null;
                SetState(DictationState.Idle);
            }
        }
        catch (Exception ex) when (IsEmptyTranscription(ex))
        {
            await SettleAsync(realtimeStop);
            deps.Recovery.ClearState();
            capture?.DeleteWav();
            if (generation != stopGeneration || State != DictationState.Processing)
            {
                return;
            }

            RecordingStartTime = null;
            deps.Feedback.ShowWarning(null);
            SetState(DictationState.Idle);
            deps.Feedback.ShowInfo(DictationMessages.NoSpeechDetected);
            Log.App.Info($"Dictation stop: empty recording cancelled without saving");
        }
        catch (Exception ex)
        {
            await SettleAsync(realtimeStop);
            Log.App.Error($"Dictation stop: ERROR {Log.Error(ex)}");
            // Local Whisper fall-back on a usage limit is P5; both branches save the audio with no text.
            if (audio is not null)
            {
                await deps.Library.AddAsync(audio, new NewRecording
                {
                    Id = recordingId,
                    Type = LibraryType,
                    DurationSeconds = duration,
                    SourceDevice = sourceDevice,
                    TranslationTargetLanguageCode = LibraryTargetLanguage,
                    CreatedAt = startTime,
                });
                deps.Recovery.ClearState();
                capture?.DeleteWav();
            }
            else
            {
                // The recorder failed: the WAV and the recovery state stay for the next launch.
                capture?.Close();
            }

            if (generation != stopGeneration || State != DictationState.Processing)
            {
                return;
            }

            deps.Feedback.ShowWarning(null);
            RecordingStartTime = null;
            SetError(DictationMessages.ForError(ex));
        }
        finally
        {
            // A cancel during processing already released it (and a later start may hold it again).
            if (generation == stopGeneration)
            {
                EndKeepAwake();
            }

            Log.App.Info($"Dictation stop: END");
        }
    }

    private RecordingType LibraryType => IsTranslation ? RecordingType.Translation : RecordingType.Voice;

    private string? LibraryTargetLanguage => IsTranslation ? TranslationTargetLanguage : null;

    private async Task StopMicrophoneAsync()
    {
        if (!microphoneRunning)
        {
            return;
        }

        microphoneRunning = false;
        await deps.Microphone.StopAsync();
    }

    private static bool IsEmptyTranscription(Exception ex) =>
        ex is EmptyTranscriptionException or TranscriptionException { Error: TranscriptionError.EmptyTranscription } and not UsageLimitExceededException;

    private static async Task SettleAsync(Task task)
    {
        try
        {
            await task;
        }
        catch (Exception)
        {
        }
    }

    /// <summary>Copies and (optionally) pastes a finished dictation, unless the user cancelled while it was
    /// processing. True when delivered.</summary>
    public async Task<bool> DeliverTranscriptAsync(string text, bool autoPaste, int? targetProcessId, CancellationToken cancellationToken)
    {
        if (State != DictationState.Processing || cancellationToken.IsCancellationRequested)
        {
            Log.App.Warning($"Dictation: state changed during processing, dropping result");
            return false;
        }

        var outcome = await deps.Delivery.CopyAndPasteAsync(text, autoPaste, targetProcessId, cancellationToken);
        Log.Clipboard.Info($"Dictation delivery: {Log.Public(outcome)}");
        deps.RecordDelivery(text, outcome == DeliveryOutcome.Pasted);
        switch (outcome)
        {
            case DeliveryOutcome.Pasted:
                await SubmitAfterPasteIfRequestedAsync(text.Length > 0, targetProcessId, cancellationToken);
                break;
            case DeliveryOutcome.CopiedOnlyElevated:
                IsForceSubmitArmed = false;
                deps.Feedback.ShowInfo(DictationMessages.PasteElevated);
                break;
            default:
                IsForceSubmitArmed = false;
                break;
        }

        return true;
    }

    /// <summary>Force submit: after a successful paste, waits 80 ms and sends the submit key. Consumes the armed flag.</summary>
    private async Task SubmitAfterPasteIfRequestedAsync(bool hasText, int? targetProcessId, CancellationToken cancellationToken)
    {
        var armed = IsForceSubmitArmed;
        IsForceSubmitArmed = false;
        if (!ForceSubmitPolicy.ShouldSubmit(armed, deps.Settings.AutoPaste, hasText, pasteSucceeded: true))
        {
            return;
        }

        try
        {
            await deps.Delay(ForceSubmitPolicy.SubmitDelay, cancellationToken);
            await deps.Delivery.SendSubmitKeyAsync(targetProcessId, cancellationToken);
            Log.App.Info($"Force submit: key sent");
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Log.App.Warning($"Force submit failed: {Log.Error(ex)}");
        }
    }

    // MARK: - Cancel

    /// <summary>Esc ×N, toggle while processing, the no-speech gate (<paramref name="forceDiscardAudio"/>).
    /// Keeps the audio as a voice row with no text when "Keep the audio when cancelled" is on.</summary>
    public async Task CancelAsync(bool forceDiscardAudio = false)
    {
        Log.App.Info($"Dictation cancel: BEGIN");
        pipelineCts?.Cancel();
        stopGeneration += 1;
        StopRequestedDuringStart = false;
        var startTime = RecordingStartTime;
        var stopTime = deps.Clock.UtcNow;

        var liveSession = live;
        live = null;
        if (liveSession is not null)
        {
            await liveSession.CancelAsync();
        }

        await StopRealtimeSessionAsync(finalize: false, microphoneTail: null);
        DeactivateKeyboard(disarm: true);

        var capture = pipeline;
        pipeline = null;
        if (!forceDiscardAudio && deps.Settings.EscapeCancelSaveAudio && microphoneRunning && capture is not null)
        {
            try
            {
                var device = currentDevice;
                await StopMicrophoneAsync();
                var audio = DictationCapturePipeline.EncodeFlac(capture.CloseAndRead());
                var duration = startTime is { } start ? Math.Max(0, (stopTime - start).TotalSeconds) : 0;
                await deps.Library.AddAsync(audio, new NewRecording
                {
                    Type = LibraryType,
                    DurationSeconds = duration,
                    SourceDevice = device,
                    TranslationTargetLanguageCode = LibraryTargetLanguage,
                    CreatedAt = startTime,
                });
                Log.App.Info($"Dictation cancel: audio saved");
            }
            catch (Exception ex)
            {
                Log.App.Warning($"Dictation cancel: could not save the audio {Log.Error(ex)}");
                deps.Microphone.Cancel();
                microphoneRunning = false;
            }

            capture.Discard();
        }
        else
        {
            if (microphoneRunning)
            {
                deps.Microphone.Cancel();
                microphoneRunning = false;
            }

            capture?.Discard();
        }

        EndKeepAwake();
        deps.Recovery.ClearState();
        deps.Keyboard.ResetHandsFreeMode();
        RecordingStartTime = null;
        deps.Feedback.ShowWarning(null);
        SetState(DictationState.Idle);
        Log.App.Info($"Dictation cancel: END");
    }

    private async Task HandleNoSpeechAsync()
    {
        if (State != DictationState.Recording)
        {
            return;
        }

        Log.App.Info($"Dictation: no speech in the first 15 s, cancelling");
        await CancelAsync(forceDiscardAudio: true);
        deps.Feedback.ShowInfo(DictationMessages.NoSpeechDetected);
    }

    private void DeactivateKeyboard(bool disarm)
    {
        StopSilenceMonitor();
        deps.Keyboard.DeactivateEscapeCancel();
        forceSubmitActive = false;
        deps.Keyboard.DeactivateForceSubmit();
        if (disarm)
        {
            IsForceSubmitArmed = false;
        }
    }

    // MARK: - Stop after silence

    // Port of: startDictationSilenceMonitor / applySilenceDecision. Installed before the recorder starts.
    private void StartSilenceMonitor()
    {
        StopSilenceMonitor();
        ISilenceMonitor? monitor = null;
        monitor = deps.SilenceMonitors.Create(Mode, decision => deps.Post(() =>
        {
            if (silence == monitor && monitor is not null)
            {
                _ = ApplySilenceDecisionAsync(decision);
            }
        }));
        silence = monitor;
    }

    private void StopSilenceMonitor()
    {
        if (silence is not { } monitor)
        {
            return;
        }

        silence = null;
        monitor.Finish();
        deps.Feedback.ShowSilenceCountdown(null);
    }

    private async Task ApplySilenceDecisionAsync(SilenceAutoStopDecision decision)
    {
        // A held hold-to-record key means the person is still in control.
        if (deps.Keyboard.IsHoldingToRecord || State != DictationState.Recording)
        {
            decision = SilenceAutoStopDecision.KeepRecording;
        }

        switch (decision)
        {
            case SilenceAutoStopDecision.CountdownDecision countdown:
                deps.Feedback.ShowSilenceCountdown(countdown.SecondsLeft);
                break;
            case SilenceAutoStopDecision.StopNow:
                deps.Feedback.ShowSilenceCountdown(null);
                Log.App.Info($"Silence auto-stop: stopping recording after silence");
                deps.Keyboard.ResetHandsFreeMode();
                await StopIfRecordingAsync();
                break;
            default:
                deps.Feedback.ShowSilenceCountdown(null);
                break;
        }
    }

    // MARK: - Realtime session

    private RealtimeLink StartRealtimeSession()
    {
        var link = new RealtimeLink(deps.Cloud.CreateRealtimeSession(), IsTranslation ? TranslationTargetLanguage : null);
        link.Coalescer = new RealtimeTokenCoalescer(deps.Scheduler, events => deps.Post(() => ShowLiveText(link, events)));
        link.TokensHandler = tokens =>
        {
            link.Process(tokens);
            link.Coalescer.Add(tokens);
        };
        link.StatusHandler = status => deps.Post(() =>
        {
            if (link.Active && realtime == link)
            {
                deps.Feedback.ShowConnectionStatus(status);
            }
        });
        link.Session.TokensReceived += link.TokensHandler;
        link.Session.StatusChanged += link.StatusHandler;
        realtime = link;
        _ = ConnectRealtimeAsync(link);
        return link;
    }

    private RealtimeSessionOptions RealtimeOptions()
    {
        var hints = IsTranslation ? activeTranslationHints : deps.Settings.SpeechLanguageHints;
        return IsTranslation
            ? new RealtimeSessionOptions
            {
                // No cleanup field: the translation is cleaned after Stop.
                LanguageHints = hints,
                StrictLanguageHints = hints.Count > 0,
                EnableSpeakerDiarization = false,
                Translation = new RealtimeTranslationConfig.OneWay(TranslationTargetLanguage!),
            }
            : new RealtimeSessionOptions
            {
                LanguageHints = hints,
                StrictLanguageHints = hints.Count > 0,
                EnableSpeakerDiarization = false,
                // Ask the proxy to push cleaned text with `finished`: saves the cleanup round trip.
                CleanupFillerWords = deps.Settings.FillerWords,
            };
    }

    private async Task ConnectRealtimeAsync(RealtimeLink link)
    {
        try
        {
            await link.Session.ConnectAsync(RealtimeOptions());
            deps.Post(() =>
            {
                if (realtime == link && link.Active)
                {
                    link.Enabled = true;
                    deps.Feedback.ShowConnectionStatus(RealtimeConnectionStatus.Connected);
                }
            });
            Log.Transcription.Info($"Dictation RT connected");
        }
        catch (Exception ex)
        {
            Log.Transcription.Warning($"Dictation RT connection failed: {Log.Error(ex)}");
            deps.Post(() =>
            {
                if (realtime != link || !link.Active)
                {
                    return;
                }

                pipeline?.DetachRealtime();
                link.Enabled = false;
                deps.Feedback.ShowConnectionStatus(RealtimeConnectionStatus.Failed(FailureReason(ex)));
            });
        }
    }

    private static RealtimeFailureReason FailureReason(Exception ex) => ex is RealtimeTranscriptionException realtimeError
        ? realtimeError.Kind switch
        {
            RealtimeErrorKind.UsageLimitExceeded => RealtimeFailureReason.UsageLimit,
            RealtimeErrorKind.UpgradeRequired => RealtimeFailureReason.UpgradeRequired,
            RealtimeErrorKind.SessionExpired => RealtimeFailureReason.SessionExpired,
            _ => RealtimeFailureReason.ProxyError,
        }
        : RealtimeFailureReason.ProxyError;

    private void ShowLiveText(RealtimeLink link, IReadOnlyList<CoalescedTranscriptEvent> events)
    {
        if (!link.Active || State != DictationState.Recording)
        {
            return;
        }

        foreach (var item in events)
        {
            if (item is CoalescedTranscriptEvent.Tokens tokens)
            {
                link.Display.Process(tokens.Items, translationOutputOnly: IsTranslation);
            }
        }

        if (live is { } session)
        {
            foreach (var item in events)
            {
                if (item is CoalescedTranscriptEvent.Tokens tokens)
                {
                    session.ProcessTokens(tokens.Items);
                }
            }

            return;
        }

        deps.Feedback.ShowLiveText(link.Display.FinalText, link.Display.ProvisionalText);
    }

    // Port of: stopVoiceRealtimeSession(finalize:) (cloud branch).
    private async Task<RealtimeSessionStopResult> StopRealtimeSessionAsync(bool finalize, Task? microphoneTail)
    {
        if (!finalize)
        {
            pipeline?.DetachRealtime();

            // P5 S1: a cancel or a failed start ends the own engine too.
            if (ownEngineSession is { } own)
            {
                ownEngineSession = null;
                await own.CancelAsync();
            }
        }

        var link = realtime;
        realtime = null;
        if (link is null)
        {
            return RealtimeSessionStopResult.Empty;
        }

        CancellationTokenSource? optimisticCts = null;
        try
        {
            if (!link.Enabled)
            {
                // Stop beat the handshake: make sure a late proxy_ready does not leave a live session behind.
                await link.Session.DisconnectAsync();
                return RealtimeSessionStopResult.Empty;
            }

            var preFinalizeText = finalize ? link.BestText() : string.Empty;
            Task<string>? optimisticCleanup = null;
            if (finalize && !string.IsNullOrWhiteSpace(preFinalizeText))
            {
                optimisticCts = new CancellationTokenSource();
                optimisticCleanup = deps.Cloud.CleanAsync(preFinalizeText, deps.Settings.FillerWords, RealtimeCleanupTimeout, optimisticCts.Token);
            }

            var finalizeResult = RealtimeFinalizeResult.Skipped;
            if (finalize)
            {
                // Wait for the mic buffer that was filling at Stop, so the last words reach the socket.
                if (microphoneTail is not null)
                {
                    await SettleAsync(microphoneTail);
                }

                finalizeResult = await link.Session.FinalizeAsync(RealtimeFinalizeProfile.DictationFast);
            }

            var serverCleanedText = finalize && finalizeResult.DidReceiveFinishedSignal ? link.Session.ServerCleanedText : null;
            await link.Session.DisconnectAsync();

            var text = link.BestText().Trim();
            var preFinalizeTrimmed = preFinalizeText.Trim();
            var textChanged = text != preFinalizeTrimmed;
            string? optimisticCleaned = null;
            if (serverCleanedText is null && optimisticCleanup is not null && !textChanged)
            {
                optimisticCleaned = await optimisticCleanup;
            }
            else
            {
                optimisticCts?.Cancel();
            }

            Log.Transcription.Info(
                $"Dictation RT stop: finalizeProfile={Log.Public(finalizeResult.ProfileName)}, finished={finalizeResult.DidReceiveFinishedSignal}, timedOut={finalizeResult.TimedOut}, textChangedAfterFinalize={textChanged}, optimisticCleanupReused={optimisticCleaned is not null}, serverCleanedOnFinish={serverCleanedText is not null}");
            return new RealtimeSessionStopResult(text, preFinalizeTrimmed, optimisticCleaned, finalizeResult)
            {
                ServerCleanedText = serverCleanedText,
                OriginalText = link.OriginalText(),
            };
        }
        finally
        {
            link.Active = false;
            link.Session.TokensReceived -= link.TokensHandler;
            link.Session.StatusChanged -= link.StatusHandler;
            optimisticCts?.Dispose();
        }
    }

    // Port of: cleanRealtimeResultText
    private async Task<string> CleanRealtimeResultTextAsync(string rawText, RealtimeSessionStopResult realtimeResult, CancellationToken cancellationToken)
    {
        if (realtimeResult.ServerCleanedText is { } serverCleaned && !string.IsNullOrWhiteSpace(serverCleaned))
        {
            Log.App.Info($"Dictation: using cleaned text pushed with finish");
            return deps.Cloud.LocalLexiconPostprocess(serverCleaned);
        }

        if (realtimeResult.OptimisticCleanedText is { } optimistic && !realtimeResult.TextChangedAfterFinalize)
        {
            Log.App.Info($"Dictation: reusing optimistic cleanup result");
            return optimistic;
        }

        return await deps.Cloud.CleanAsync(rawText, deps.Settings.FillerWords, RealtimeCleanupTimeout, cancellationToken);
    }

    // MARK: - State

    private void SetError(DictationMessage message)
    {
        RecordingStartTime = null;
        SetState(DictationState.Error, error: message);
    }

    // Port of: handleRecordingStateChange (success → idle after 1.5 s, error → idle after 2.0 s).
    private void SetState(DictationState state, DictationMessage? error = null, string? resultText = null)
    {
        autoResetCts?.Cancel();
        autoResetCts = null;
        State = state;
        deps.Feedback.ShowState(state, error, resultText);
        StateChanged?.Invoke(state);

        var delay = state switch
        {
            DictationState.Success => SuccessResetDelay,
            DictationState.Error => ErrorResetDelay,
            _ => (TimeSpan?)null,
        };
        if (delay is { } wait)
        {
            var cts = new CancellationTokenSource();
            autoResetCts = cts;
            _ = AutoResetAsync(state, wait, cts.Token);
        }
    }

    private async Task AutoResetAsync(DictationState from, TimeSpan wait, CancellationToken cancellationToken)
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
            SetState(DictationState.Idle);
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

    /// <param name="translationTarget">Translation: the target of the one-way session; null for dictation.</param>
    private sealed class RealtimeLink(IDictationRealtimeSession session, string? translationTarget)
    {
        private readonly RealtimeVoiceAccumulator? voice = translationTarget is null ? new() : null;
        private readonly RealtimeTranslationAccumulator? translation = translationTarget is null ? null : new(translationTarget);

        public IDictationRealtimeSession Session { get; } = session;

        public void Process(IReadOnlyList<RealtimeToken> tokens)
        {
            voice?.Process(tokens);
            translation?.Process(tokens);
        }

        public string BestText() => voice?.BestText() ?? translation!.BestText();

        /// <summary>The spoken words (translation: the original tokens), for the output picker at Stop.</summary>
        public string OriginalText() => voice?.BestText() ?? translation!.OriginalText();

        public LiveText Display { get; } = new();

        public RealtimeTokenCoalescer Coalescer { get; set; } = null!;

        public Action<IReadOnlyList<RealtimeToken>> TokensHandler { get; set; } = _ => { };

        public Action<RealtimeConnectionStatus> StatusHandler { get; set; } = _ => { };

        /// <summary>proxy_ready arrived (Swift voiceRealtimeSessionEnabled).</summary>
        public bool Enabled { get; set; }

        public bool Active { get; set; } = true;
    }

    // Port of: LiveDictationOverlayStore.processTokens (Diduny/Features/DictationOverlay/LiveDictationOverlayStore.swift),
    // the voice and translation modes; the spoken-words fallback text of the output picker is P5.
    /// <summary>The panel's copy of the text: final tokens append, non-final tokens are the latest snapshot. A
    /// translation shows only the translation output tokens.</summary>
    private sealed class LiveText
    {
        public string FinalText { get; private set; } = string.Empty;

        public string ProvisionalText { get; private set; } = string.Empty;

        public void Process(IReadOnlyList<RealtimeToken> tokens, bool translationOutputOnly)
        {
            var provisional = string.Empty;
            var receivedFinal = false;
            foreach (var token in tokens)
            {
                if (token.Text.Length == 0)
                {
                    continue;
                }

                if (token.IsFinal)
                {
                    receivedFinal = true;
                }

                if (translationOutputOnly && !token.IsTranslationOutput)
                {
                    continue;
                }

                if (token.IsFinal)
                {
                    FinalText += token.Text;
                }
                else
                {
                    provisional += token.Text;
                }
            }

            if (provisional.Length > 0)
            {
                ProvisionalText = provisional;
            }
            else if (receivedFinal)
            {
                ProvisionalText = string.Empty;
            }
        }
    }
}
