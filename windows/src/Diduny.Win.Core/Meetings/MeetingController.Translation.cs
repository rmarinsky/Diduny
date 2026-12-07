using Diduny.Win.Core.Dictation;
using Diduny.Win.Core.Engines;
using Diduny.Win.Core.Languages;
using Diduny.Win.Core.Library;
using Diduny.Win.Core.Logging;
using Diduny.Win.Core.Meetings.Engine;
using Diduny.Win.Core.Meetings.Translation;
using Diduny.Win.Core.Net;
using Diduny.Win.Core.Realtime;

namespace Diduny.Win.Core.Meetings;

// Port of: AppDelegate+MeetingTranslationRecording (Diduny/App/AppDelegate+MeetingTranslationRecording.swift):
// toggleMeetingTranslationRecording, startMeetingTranslationRecording (cloud and the after-Stop engines),
// setupRealtimeMeetingTranslation, filterMeetingTranslatedTokens, stopMeetingTranslationRecording,
// finishMixedMeetingTranslation and the escape handler (shared with the meeting); the translation branch of
// AppDelegate+MeetingEngineSessions (two_way, hints strict, speaker labels, not coalesced, the pair restart,
// translateMeetingParts / standInParts) and LiveMeetingInputs.pickMeetingTranslationEngine. Spec 11 section 4.
// The live session runs on the meeting's MeetingEngineController (S1), so Between restarts through the switch machine
// and the Engine field switches engines while it records.
/// <summary>
/// The Translate meeting of <see cref="MeetingController"/>: one meeting at a time, <see cref="Kind"/> tells the tray and
/// the panel which one runs. No chapter key, no calendar link, no "No speaker labels" message.
/// </summary>
public sealed partial class MeetingController
{
    /// <summary>The refusal messages of a Translate meeting show 4 s (Mac <c>showInfo(duration: 4)</c>).</summary>
    public static readonly TimeSpan TranslationRefusalDuration = TimeSpan.FromSeconds(4);

    private readonly TranslationTimestampBackfill translationBackfill = new();
    private readonly List<TranslateMeetingTurn> translationEarlierTurns = [];
    private TranslateMeetingTranscript? translatePanel;
    private string? translationModel;
    private Task translationPairUpdate = Task.CompletedTask;

    /// <summary>Pair, engine route, Diduny translation and the after-Stop queue. Null: Translate meeting refuses (logged).</summary>
    public IMeetingTranslationServices? TranslationServices { get; init; }

    /// <summary>The kind of the current (or last) meeting.</summary>
    public MeetingKind Kind { get; private set; } = MeetingKind.Meeting;

    /// <summary>The pair of the current (or last) Translate meeting.</summary>
    public TranslationLanguagePair? TranslationPair { get; private set; }

    /// <summary>The engine of the current (or last) meeting.</summary>
    public string EngineId => Running.Engine;

    /// <summary>The Translate meeting tile, tray item and shortcut: idle → start, recording → stop, processing →
    /// cancel. A plain meeting that runs refuses with "Stop current recording first".</summary>
    private async Task ToggleTranslationAsync(MeetingStartRequest request)
    {
        Log.App.Info($"Meeting translation toggle, state {Log.Public(State)}, kind {Log.Public(Kind)}");
        switch (State)
        {
            case MeetingState.Idle:
                await StartTranslationAsync(request);
                break;
            case MeetingState.Recording or MeetingState.Processing when Kind != MeetingKind.Translation:
                deps.Feedback.ShowInfo(DictationMessages.StopCurrentRecordingFirst);
                break;
            case MeetingState.Recording:
                await StopTranslationAsync();
                break;
            case MeetingState.Processing:
                await CancelAsync(deps.Settings.EscapeCancelSaveAudio);
                break;
            default:
                break;
        }
    }

    /// <summary>Between, while a live Translate meeting records: the live session restarts with
    /// <paramref name="pair"/> through the switch machine (Mac <c>restartLive(pair:)</c>); the text so far stays and the
    /// panel shows "06:22 · now EN ↔ PL" once the new session is live. Ignored otherwise.</summary>
    public async Task ChangeTranslationPairAsync(TranslationLanguagePair pair)
    {
        ArgumentNullException.ThrowIfNull(pair);
        if (Kind != MeetingKind.Translation || State != MeetingState.Recording || engine is not { } running
            || !running.Machine.Running.IsLive || TranslationPair is not { } current
            || (pair.LanguageA == current.LanguageA && pair.LanguageB == current.LanguageB))
        {
            return;
        }

        Log.App.Info($"Meeting translation: pair restart to {Log.Public(pair.Id)}");
        running.RestartLive(pair);
        await translationPairUpdate;
    }

    /// <summary>A pick in the Translate meeting's Engine field while it records (Mac
    /// <c>pickMeetingTranslationEngine</c>): Diduny Cloud translates live, any other engine records for after Stop.</summary>
    public void SwitchTranslationEngine(string engineId)
    {
        ArgumentNullException.ThrowIfNull(engineId);
        if (Kind != MeetingKind.Translation)
        {
            return;
        }

        SwitchTo(engineId == MeetingEngineIds.DidunyCloud ? MeetingEngineTarget.Live(engineId) : MeetingEngineTarget.AfterStopOnly(engineId));
    }

    // MARK: - Start (spec 11 section 4.2)

    private async Task StartTranslationAsync(MeetingStartRequest request)
    {
        if (TranslationServices is not { } services)
        {
            Log.App.Warning($"Meeting translation start: no translation services, ignored");
            return;
        }

        if (deps.Host.IsAnotherRecordingActive)
        {
            Log.App.Warning($"Meeting translation start: another recording mode is active");
            deps.Feedback.ShowInfo(DictationMessages.StopCurrentRecordingFirst);
            return;
        }

        // Its own engine setting; live two-way translation runs on Diduny Cloud only.
        var route = services.Route(request.EngineOverride);
        if (RunTimeRouting.StartError(route) is { } refusal)
        {
            Log.App.Warning($"Meeting translation start refused: {Log.Public(route.EngineId)} {Log.Public(refusal)}");
            deps.Feedback.ShowInfo(EngineMessageKeys.ForRefusal(refusal) with { Duration = TranslationRefusalDuration });
            return;
        }

        if (!route.IsCloud && !services.TranslationAvailable)
        {
            // Whisper, Parakeet, ElevenLabs: transcribed after Stop, then the Diduny text step translates (Mac 10A).
            Log.App.Warning($"Meeting translation start: the Diduny text step is unavailable, signedIn={services.IsSignedIn}");
            deps.Feedback.ShowInfo(new DictationMessage(
                services.IsSignedIn ? MeetingTranslationKeys.NeedsQuota : MeetingTranslationKeys.NeedsSignIn,
                TranslationRefusalDuration));
            return;
        }

        var pair = request.Pair ?? services.ResolvePair();
        services.MarkPairUsed(pair);
        Kind = MeetingKind.Translation;
        TranslationPair = pair;
        translationModel = route.ModelId;
        translationBackfill.Reset();
        translatePanel = new TranslateMeetingTranscript(pair);
        translationEarlierTurns.Clear();
        translationPairUpdate = Task.CompletedTask;

        // Mac: start Live(diduny-cloud) with the Record only engine after Stop; any other engine records for after Stop.
        target = route.IsCloud ? MeetingEngineTarget.Live(route.EngineId) : MeetingEngineTarget.AfterStopOnly(route.EngineId);
        var afterStopEngine = route.IsCloud ? engines.RecordOnlyEngine : route.EngineId;

        var myGeneration = ++generation;
        phase = Phase.Starting;
        deps.Feedback.ShowTranslateMeeting(new TranslateMeetingSession(pair, route.EngineId, target.IsLive));
        SetState(MeetingState.Processing);
        if (target.IsLive)
        {
            deps.Cloud.PrefetchAccessToken();
        }

        silenceStopEnabled = services.SilenceAutoStopEnabled;
        silenceStopSeconds = services.SilenceAutoStopSeconds;
        BeginKeepAwake();

        // The socket connects before capture, so the handshake overlaps the capture start; early audio is buffered.
        var connect = StartEngine(new MeetingStartRoute(target, afterStopEngine));

        MeetingCaptureStarted started;
        try
        {
            started = await capture.StartAsync(
                deps.Settings.AudioSource,
                deps.Settings.PreferredDeviceUid,
                (float)deps.Settings.MicGain,
                (float)deps.Settings.SystemGain,
                CancellationToken.None,
                InProgressRecordingManifest.RecordingTypeKind.MeetingTranslation);
        }
        catch (Exception ex)
        {
            Log.App.Error($"Meeting translation start failed: {Log.Error(ex)}");
            await StopEngineAsync(finalize: false);
            EndKeepAwake();
            if (myGeneration == generation && State == MeetingState.Processing)
            {
                phase = Phase.None;
                SetError(new DictationMessage(ex is IOException ? MeetingMessageKeys.FileCreationFailed : MeetingMessageKeys.StartFailed));
            }

            return;
        }

        // Mac startInitial(wait: true): the recording shows only after the socket answered; a failed socket does not stop it.
        await connect;
        if (myGeneration != generation || State != MeetingState.Processing)
        {
            Log.App.Warning($"Meeting translation start: cancelled during start, aborting");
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

        ShowTranslateTurns();
        RefreshPanel();
        StartLevelPump();
        await deps.Library.BeginMeetingRecordingAsync(
            started.RecordingId, RecordingType.MeetingTranslation, RecordingStartTime, translationTargetLanguageCode: pair.LanguageB);

        // Esc ×3 only: Ctrl+Alt+B stays with the front app (no chapters in a Translate meeting).
        deps.Keyboard.ActivateEscapeCancel();
        deps.Recovery.SaveState(new RecoveryState
        {
            TempFilePath = Path.Combine(started.DirectoryPath, InProgressRecordingStore.ChunkFileName(1)),
            StartTime = RecordingStartTime.Value,
            RecordingType = RecoveryRecordingType.MeetingTranslation,
            TranslationTargetLanguage = pair.LanguageB,
        });
        Log.App.Info($"Meeting translation start: recording {started.RecordingId}, engine={Log.Public(route.EngineId)}, live={target.IsLive}");
    }

    // Port of: the translation branch of the meeting session config (AppDelegate+MeetingEngineSessions.swift 411-431):
    // two_way, the pair's hints strict, speaker labels, not coalesced. A restart connects with the pending pair.
    private CloudMeetingLiveTranscriber MakeTranslationSession(MeetingSessionCallbacks callbacks)
    {
        var pair = engine?.PendingPair ?? TranslationPair!;
        var hints = TranslationServices?.LanguageHints(pair) ?? pair.Codes;
        var options = new RealtimeSessionOptions
        {
            LanguageHints = hints,
            StrictLanguageHints = hints.Count > 0,
            EnableSpeakerDiarization = true,
            Translation = new RealtimeTranslationConfig.TwoWay(pair.LanguageA, pair.LanguageB),
        };
        return new CloudMeetingLiveTranscriber(deps.Cloud.CreateRealtimeSession(), options, deps.Scheduler, callbacks, coalesce: false);
    }

    // Port of: the token filter of AppDelegate+MeetingEngineSessions (215-234, 355-401): the saved text keeps only
    // translated tokens, the panel shows the whole two-way stream; a segment boundary resets the backfill.
    private void ApplyTranslationTokens(IReadOnlyList<CoalescedTranscriptEvent> events)
    {
        if (TranslationPair is not { } pair)
        {
            return;
        }

        foreach (var item in events)
        {
            switch (item)
            {
                case CoalescedTranscriptEvent.Tokens tokens:
                    var annotated = translationBackfill.Annotate(tokens.Items);
                    live.Process(MeetingTranslatedTokenFilter.Filter(annotated, pair.LanguageB));
                    translatePanel?.Process(annotated);
                    break;
                case CoalescedTranscriptEvent.SegmentBoundary:
                    live.MarkSegmentBoundary();
                    translationBackfill.Reset();
                    break;
                default:
                    break;
            }
        }

        if (State == MeetingState.Recording)
        {
            ShowTranslateTurns();
        }
    }

    /// <summary>The restarted session is live with <paramref name="pair"/>: marker, new target, panel reset.</summary>
    private void CommitTranslationPair(TranslationLanguagePair pair)
    {
        if (Kind != MeetingKind.Translation || translatePanel is not { } panel)
        {
            return;
        }

        var elapsed = RecordingStartTime is { } start ? Math.Max(0, (deps.Clock.UtcNow - start).TotalMilliseconds) : 0;
        var time = new TimedTranscriptSegment { StartMilliseconds = (int)elapsed, Text = string.Empty }.TimestampLabel;
        translationEarlierTurns.AddRange(panel.Turns);
        translationEarlierTurns.Add(new TranslateMeetingTurn
        {
            Id = -translationEarlierTurns.Count - 1,
            Marker = new MeetingTrText(MeetingTranslationKeys.PairChanged, [time, pair.ShortLabel]),
        });
        TranslationPair = pair;
        TranslationServices?.MarkPairUsed(pair);
        panel.Reset(pair);
        translationBackfill.Reset();
        deps.Feedback.ShowTranslateMeeting(new TranslateMeetingSession(pair, Running.Engine, Running.IsLive));
        ShowTranslateTurns();
        if (RecordingId is { } id)
        {
            translationPairUpdate = deps.Library.UpdateAsync(id, r => r with { TranslationTargetLanguageCode = pair.LanguageB });
        }

        Log.App.Info($"Meeting translation: pair changed to {Log.Public(pair.Id)}");
    }

    private void ShowTranslateTurns()
    {
        if (translatePanel is { } panel)
        {
            deps.Feedback.ShowTranslateMeetingTurns([.. translationEarlierTurns, .. panel.Turns]);
        }
    }

    // MARK: - Stop (spec 11 section 4.5)

    private async Task StopTranslationAsync()
    {
        if (State != MeetingState.Recording || RecordingId is not { } recordingId || TranslationPair is not { } pair)
        {
            return;
        }

        Log.App.Info($"Meeting translation stop: BEGIN");
        var pasteTarget = deps.Delivery.ForegroundProcessId();
        DeactivateKeyboard();
        var myGeneration = ++generation;
        phase = Phase.Stopping;
        SetState(MeetingState.Processing);
        deps.Feedback.ShowSilenceCountdown(null);

        var startTime = RecordingStartTime ?? deps.Clock.UtcNow;
        await StopEngineAsync(finalize: true);
        var stopTime = deps.Clock.UtcNow;
        var duration = Math.Max(0, (stopTime - startTime).TotalSeconds);

        var stopped = await capture.StopAsync();
        if (stopped.StitchedPath is null || stopped.SkippedChunks > 0)
        {
            Log.App.Error($"Meeting translation stop: {stopped.SkippedChunks} chunks skipped, keeping the folder for recovery");
            await deps.Library.MarkNeedsRecoveryAsync(recordingId, stopTime, duration);
            FinishProcessingWithError(myGeneration, new DictationMessage(MeetingMessageKeys.CaptureFailed));
            return;
        }

        var machine = engine?.Machine;
        var history = machine?.History ?? [new MeetingEngineSpan(target, 0)];
        var afterStopEngine = machine?.AfterStopEngine ?? target.Engine;
        var mixed = history.Count > 1 || history[0].FailedAtFrame is not null;
        var afterStop = mixed || !history[0].Target.IsLive;

        // An engine on this PC reads a WAV: the queue job gets its own copy before the FLAC replaces the stitch.
        var wavCopy = afterStop && !mixed ? CopyForQueue(recordingId, stopped.StitchedPath) : null;
        var audioPath = Compress(stopped.StitchedPath, stopped.TotalFrames);
        if (!await deps.Library.FinalizeInProgressRecordingAsync(recordingId, audioPath, duration, stopTime, ProcessingStatus.Processing))
        {
            Log.App.Error($"Meeting translation stop: library save failed, keeping the folder for recovery");
            DeleteCopy(wavCopy);
            await deps.Library.MarkNeedsRecoveryAsync(recordingId, stopTime, duration);
            FinishProcessingWithError(myGeneration, new DictationMessage(MeetingMessageKeys.CaptureFailed));
            return;
        }

        await deps.Library.AttachTracksAsync(recordingId, stopped.TracksPath);
        if (mixed)
        {
            // Port of: translateMeetingParts + finishMixedMeetingTranslation: the live text of each span stays, only the
            // rest goes to its engine; empty parts (unusable offsets) translate the whole recording on the after-Stop engine.
            var parts = StandInParts(TranslatePlan.Plan(
                history,
                engine?.LiveTexts ?? new Dictionary<int, string>(),
                afterStopEngine,
                (int)Math.Min(stopped.TotalFrames, int.MaxValue),
                MeetingWav.SampleRate,
                stopped.SkippedChunks));
            await QueueTranslationAsync(recordingId, pair, parts, afterStopEngine, null);
            return;
        }

        if (afterStop)
        {
            await QueueTranslationAsync(recordingId, pair, [], target.Engine, wavCopy);
            return;
        }

        live.CommitProvisional();
        var saved = live.FinalTranscriptText.Trim();
        try
        {
            string text;
            if (saved.Length > 0)
            {
                text = TranscriptCleanupService.ReplaceSemicolonsWithCommas(saved);
                Log.App.Info($"Meeting translation: live text chars={text.Length}");
            }
            else
            {
                Log.App.Info($"Meeting translation: no live text, translating the recording");
                var library = deps.Library.Items.FirstOrDefault(r => r.Id == recordingId);
                text = await TranslationServices!.TranslateTwoWayAsync(
                    library is null ? audioPath : deps.Library.AudioPath(library), pair, CancellationToken.None);
            }

            if (myGeneration != generation || State != MeetingState.Processing)
            {
                Log.App.Warning($"Meeting translation stop: cancelled during processing, the audio stays");
                await deps.Library.UpdateStatusAsync(recordingId, ProcessingStatus.Unprocessed);
                deps.Recovery.ClearState();
                CleanupFolder(recordingId);
                return;
            }

            var outcome = await deps.Delivery.CopyAndPasteAsync(text, deps.Settings.AutoPaste, pasteTarget, CancellationToken.None);
            Log.Clipboard.Info($"Meeting translation delivery: {Log.Public(outcome)}");
            LastTranscription = text;
            FinishProcessing(MeetingState.Success);
            await deps.Library.CompleteTranscriptionAsync(
                recordingId,
                ProcessingStatus.Translated,
                text,
                segments: null,
                TranscriptVersion.VersionKind.Translation,
                translationTargetLanguageCode: pair.LanguageB,
                provenance: new GeneratedTranscriptProvenance { Provider = MeetingEngineIds.DidunyCloud },
                provider: "cloud");
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Log.App.Error($"Meeting translation failed: {Log.Error(ex)}");
            await deps.Library.UpdateStatusAsync(recordingId, ProcessingStatus.Unprocessed, error: ex.GetType().Name);
            CleanupFolder(recordingId);
            FinishProcessingWithError(myGeneration, new DictationMessage(MeetingTranslationKeys.Failed, null, [DictationMessages.ForError(ex)]));
            return;
        }

        deps.Recovery.ClearState();
        CleanupFolder(recordingId);
        if (deps.Settings.PlaySoundOnCompletion)
        {
            deps.Feedback.PlayCompletionSound();
        }

        Log.App.Info($"Meeting translation stop: END");
    }

    // Port of: standInParts: each after-Stop part gets the engine that can run at Stop; none keeps the part as it is.
    private List<MeetingTranscriptPart> StandInParts(IReadOnlyList<MeetingTranscriptPart> parts) =>
        [.. parts.Select(part => part is MeetingTranscriptPart.AfterStop afterStop && engines.ResolveAfterStop(afterStop.Engine).Engine is { } engineId
            ? afterStop with { Engine = engineId }
            : part)];

    // Port of: finishMixedMeetingTranslation: the row stays processing; empty parts → translate with the engine
    // override, else translateParts.
    private async Task QueueTranslationAsync(Guid recordingId, TranslationLanguagePair pair, List<MeetingTranscriptPart> parts, string engineId
, string? wavCopy)
    {
        await deps.Library.UpdateStatusAsync(recordingId, ProcessingStatus.Processing, translationTargetLanguageCode: pair.LanguageB);
        var queued = parts.Count == 0
            ? TranslationServices!.EnqueueTranslate(recordingId, pair.LanguageB, engineId, translationModel, wavCopy)
            : deps.Queue.Enqueue(recordingId, new MeetingQueueRequest(MeetingQueueAction.TranslateParts)
            {
                Parts = parts,
                TargetLanguage = pair.LanguageB,
                WhisperModelOverride = translationModel,
            });
        if (queued)
        {
            deps.Feedback.ShowInfo(MeetingMessages.TranscribingInBackground);
        }
        else
        {
            DeleteCopy(wavCopy);
            await deps.Library.UpdateStatusAsync(recordingId, ProcessingStatus.Unprocessed);
        }

        CleanupFolder(recordingId);
        deps.Recovery.ClearState();
        LastTranscription = null;
        FinishProcessing(MeetingState.Success);
        Log.App.Info($"Meeting translation stop: queued={queued} engine={Log.Public(engineId)} parts={parts.Count}");
    }

    private static string? CopyForQueue(Guid recordingId, string stitchedWav)
    {
        try
        {
            var directory = Path.Combine(Path.GetTempPath(), "Diduny");
            Directory.CreateDirectory(directory);
            var copy = Path.Combine(directory, $"{recordingId:N}.translate.wav");
            File.Copy(stitchedWav, copy, overwrite: true);
            return copy;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.App.Warning($"Meeting translation: WAV copy failed, the queue reads the library audio {Log.Error(ex)}");
            return null;
        }
    }

    private static void DeleteCopy(string? path)
    {
        if (path is null)
        {
            return;
        }

        try
        {
            File.Delete(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.App.Warning($"Meeting translation: WAV copy not deleted {Log.Error(ex)}");
        }
    }
}
