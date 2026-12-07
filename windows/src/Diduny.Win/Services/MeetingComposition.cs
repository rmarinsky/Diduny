using Diduny.Win.Core.Dictation;
using Diduny.Win.Core.Dictation.Silence;
using Diduny.Win.Core.Engines;
using Diduny.Win.Core.Languages;
using Diduny.Win.Core.Library;
using Diduny.Win.Core.Logging;
using Diduny.Win.Core.Meetings;
using Diduny.Win.Core.Meetings.Detection;
using Diduny.Win.Core.Meetings.Engine;

using Diduny.Win.Core.Meetings.Speakers;
using Diduny.Win.Core.Meetings.Translation;
using Diduny.Win.Core.Net;
using Diduny.Win.Core.Processing;
using Diduny.Win.Core.Settings;
using Diduny.Win.EdgePanel;
using Diduny.Win.Native.Audio;
using Diduny.Win.Native.Clipboard;
using Diduny.Win.Native.Input;
using Diduny.Win.Native.Shell;
using Diduny.Win.Native.Whisper;
using Microsoft.UI.Dispatching;

namespace Diduny.Win.Services;

/// <summary>
/// The meeting recording (P3, spec 03), composed: WASAPI loopback and microphone, power events, Diduny Cloud live text
/// with speaker labels, the after-Stop transcription, paste, the keyboard hook and the edge panel around one
/// <see cref="MeetingController"/>. No business logic. Create and use it on the UI thread.
/// </summary>
public sealed class MeetingComposition : IDisposable
{
    private readonly PowerEvents power;
    private readonly Meetings.CallDetectionComposition callDetection; // P6 S3
    private readonly EventHandler<object> powerSourceChanged;

    public MeetingComposition(
        DispatcherQueue dispatcher,
        AppPaths paths,
        SettingsStore settings,
        Localizer strings,
        EdgePanelController panel,
        DictationComposition dictation,
        Func<KeyboardHook?> hook,
        Action<string> showToast)
    {
        void Post(Action action) => dispatcher.TryEnqueue(() => action());

        var store = new InProgressRecordingStore(paths.InProgressRecordingsDirectory);
        // P6 S1: the after-Stop queue with every engine, the lanes and the journal, and the meeting engines
        // (spec 11 sections 1 and 3.4).
        var meetingSettings = new SettingsStoreMeetingSettings(settings, dictation.DictationSettings);
        // P5 S2: vocabulary. P7 B: the live session of a calendar meeting adds its title and names (spec 12 section 3.5).
        var cloud = new CloudMeetingServices(dictation.Auth, dictation.Cleanup, dictation.RealtimeClients, () => Core.Net.SpeechUserContext.Current(settings, calendarMeeting: LinkedCalendarMeeting()));

        // P6 S2: Translate meeting services. The queue's translate and translateParts run its runner (Diduny Cloud one
        // way, Whisper into English, else the engine then the Diduny text step, POST /api/v1/translations).
        var translation = new MeetingTranslationServices(
            settings, dictation.Engines, dictation.Auth, dictation.Transcription,
            (text, target, ct) => dictation.TranslationClient.TranslateAsync(text, "auto", target, null, ct), dictation.UserContext);

        // P6 S4: Me / Others after a local engine (spec 11 section 6), shared by the queue and the controller.
        var labeler = new MeetingSpeakerLabeler(dictation.Library.TracksPath, () => new SpeakerSideNames(strings["Speakers_Me"], strings["Speakers_Others"]));
        var runner = new MeetingQueueEngineRunner(
            async (path, _, hints, ct) =>
            {
                var audio = await File.ReadAllBytesAsync(path, ct);
                var text = await dictation.Transcription.TranscribeMeetingAsync(audio, CloudTranscriptionService.ResolveLanguageConfig(hints), dictation.UserContext(), ct);
                return MeetingRunTranscript.Of(text);
            },
            async (engine, model, wavPath, ct) =>
            {
                var batch = dictation.Engines.Batch(new EngineChoice(engine, model)) ?? throw new EngineFailureException(EngineFailure.Other);
                var result = await batch.TranscribeAsync(wavPath, DictationEngines.RequestFor(engine, settings), null, ct);
                return new MeetingRunTranscript(result.Text, [.. result.Segments.Select(s => new TimedTranscriptSegment
                {
                    StartMilliseconds = (int)(s.StartSeconds * 1000),
                    EndMilliseconds = (int)(s.EndSeconds * 1000),
                    Text = s.Text,
                })]);
            },
            translate: (engine, model, path, target, ct) =>
                translation.RunnerFor(new MeetingTranslationJob(Guid.Empty, path, target, engine, model)).TranslateAsync(engine, target, model, ct))
        {
            // P7 B: a queued cloud run of a calendar meeting sends its title and names (spec 12 section 3.5).
            CloudForMeeting = async (path, _, hints, calendarMeeting, ct) =>
            {
                var audio = await File.ReadAllBytesAsync(path, ct);
                var context = Core.Net.SpeechUserContext.Current(settings, calendarMeeting: calendarMeeting);
                var text = await dictation.Transcription.TranscribeMeetingAsync(audio, CloudTranscriptionService.ResolveLanguageConfig(hints), context, ct);
                return MeetingRunTranscript.Of(text);
            },
        };
        // P9 jobs: the queue's Diduny Cloud whole-file runs go through POST /api/v1/jobs; the job id is journalled in
        // processing_queue.json, so a restart waits for the same job (spec 14 section 12).
        CloudJobService = new AsyncTranscriptionJobService(dictation.Auth, dictation.Auth.Transport);
        var cloudJobs = new CloudMeetingJobs(CloudJobService, meeting => Core.Net.SpeechUserContext.Current(settings, calendarMeeting: meeting));

        // P9 jobs end.
        var queue = new MeetingTranscriptionQueue(new MeetingQueueDependencies
        {
            CloudJobs = cloudJobs, // P9 jobs
            Library = dictation.Library,
            Runner = runner,
            HasSession = () => dictation.Auth.IsLoggedIn,
            LocalModelIsAvailable = model => dictation.WhisperModels.State is var whisper && (model ?? whisper.Selected) is { } id && whisper.Downloaded.Contains(id),
            HasElevenLabsKey = () => dictation.Keys.HasKey(MeetingEngineIds.ElevenLabs),
            LanguageHints = () => settings.SpeechLanguageHints,
            Journal = new QueueJournal(paths.ProcessingQueueFile),
            PartNotTranscribed = () => strings["MeetingEngine_PartNotTranscribed"],
            Board = Board, // P6 S4: the tray "Working on" rows (spec 11 section 9.1)
            Labeler = labeler,
            TrimmedAudio = (source, range, ct) => Native.Audio.AudioRangeExporter.PrepareAudioAsync(source, range, ct), // P7 D
        });
        Queue = queue;
        var meetingEngines = new SettingsMeetingEngines(
            dictation.Engines.Modes,
            dictation.Engines,
            () => dictation.WhisperModels.State,
            () => dictation.Auth.IsLoggedIn,
            () => cloud.CanOfferCloudTranscription,
            () => meetingSettings.RealtimeTranscriptionEnabled);

        // P6 S1 end.

        // P6 S2: the translate entry of the queue: a recovered Translate meeting gets its target and route, then the
        // meeting queue runs it (journal, lanes, board).
        var translationQueue = new MeetingTranslationQueue(queue, dictation.Library, translation.RecoveryJob);
        translation.Queue = translationQueue;
        Queue = translationQueue;
        Log.App.Info($"meeting queue resumed count={queue.ResumeInterrupted()}");

        // P6 S3 detector, read by the silence hold (spec 11 section 8); the detector is built after the controller.
        var callActivity = new CallActivityRelay();
        Recovery = new MeetingRecoveryService(dictation.Library, store, Queue);
        var delivery = new TrackingDelivery(new DictationDelivery());
        power = new PowerEvents();
        Controller = new MeetingController(new MeetingControllerDependencies
        {
            AudioSources = new WasapiMeetingAudioSources(),
            Power = power,
            Cloud = cloud,
            Queue = Queue,
            Delivery = new Delivery(delivery),
            Feedback = new EdgeTranslateMeetingFeedback( // P6 S2
                new EdgeMeetingFeedback(panel, strings, showToast, () => Controller!, () => delivery.LastOutcome),
                panel,
                () => settings.OfferedTranslationPairs,
                () => settings.MeetingTranslationShowOriginal),
            Keyboard = new HookKeyboard(hook),
            Host = new Host(() => DictationComposition.IsInProgress(dictation.Controller) || DictationComposition.IsInProgress(dictation.Translation)),
            Settings = meetingSettings,
            Library = dictation.Library,
            Store = store,
            Recovery = dictation.RecoveryState,
            Scheduler = new DispatcherDelayScheduler(dispatcher),
            Post = Post,
            // P6 S4: the tray "Working on" rows and Me / Others after a local engine (spec 11 sections 6, 9).
            ProcessingBoard = Board,
            SpeakerLabeler = labeler,
            CallActivity = Calls = new Core.Calendar.Reminders.CalendarSilenceHold(callActivity, () => LinkedCalendarMeeting(), () => DateTimeOffset.Now), // P6 S3 + P7 B: a detected call or the linked running event holds the silence stop
            Engines = meetingEngines, // P6 S1
            CreateVad = SileroVadAdapter.Create, // P6 S1
            OnBattery = IsOnBattery, // P6 S1
        })
        {
            TranslationServices = translation, // P6 S2
        };
        dictation.Recordings.MeetingRecovery = Recovery;
        dictation.Recordings.MeetingQueue = Queue;
        panel.MeetingToggleRequested += Toggle;

        // P6 S3: call detection, the meeting prompt and the call-ended offer (spec 11 section 7).
        callDetection = new Meetings.CallDetectionComposition(dispatcher, settings, strings, panel, dictation, Controller, () => IsActive);
        callActivity.Attach(callDetection.Monitor);
        // P6 S1: segment clicks, the line's link and a power-source change (the battery line) reach the controller.
        panel.MeetingSegmentRequested += Controller.SwitchTo;
        panel.MeetingLineActionRequested += Controller.RunLineAction;
        powerSourceChanged = (_, _) => Post(Controller.RefreshPanel);
        Windows.System.Power.PowerManager.PowerSupplyStatusChanged += powerSourceChanged;
        panel.TranslateMeetingToggleRequested += ToggleTranslation; // P6 S2
        panel.TranslateMeetingPairChosen += ChangeTranslationPair; // P6 S2
        panel.TranslateMeetingEngineChosen += Controller.SwitchTranslationEngine; // P6 S2: the Engine field switches while it records

        // The Engine field's rows (Parakeet stays hidden, OPEN-QUESTION Q20, as in Modes).
        panel.TranslateMeetingEngines = () =>
            [.. new[] { MeetingEngineIds.DidunyCloud, MeetingEngineIds.Whisper, MeetingEngineIds.ElevenLabs }
                .Select(id => new TranslateMeetingEngineOption(id, dictation.Engines.Readiness(id, SttJob.MeetingTranslation)))];

        panel.TranslateMeetingShowOriginalChanged += show => settings.MeetingTranslationShowOriginal = show; // P6 S2
        void UpdateTranslateMeetingTile() => panel.SetTranslateMeetingTile(translation.Route(null).EngineId, translation.ResolvePair()); // P6 S2
        UpdateTranslateMeetingTile(); // P6 S2
        settings.Changed += _ => dispatcher.TryEnqueue(UpdateTranslateMeetingTile); // P6 S2
    }

    /// <summary>P6 S4: what the queues work on, for the tray "Working on" block.</summary>
    public ProcessingBoard Board { get; } = new();

    public MeetingController Controller { get; }

    /// <summary>P9 jobs: the cloud jobs client (its <c>UsageLimitReached</c> is for the app's quota refresh).</summary>
    public AsyncTranscriptionJobService CloudJobService { get; }

    // P7 B: the calendar reminders read the power events (lock, unlock, wake) and the call detector, start the calendar
    // meeting and tell the silence hold which event the recording belongs to (spec 12 sections 4.1, 4.5).
    public PowerEvents Power => power;

    public Core.Meetings.ICallActivity Calls { get; }

    public Func<Core.Calendar.CalendarMeeting?> LinkedCalendarMeeting { get; set; } = () => null;

    public Task StartCalendarMeetingAsync(MeetingStartRequest request) => Controller.StartAsync(request);

    // P7 B end.

    public MeetingRecoveryService Recovery { get; }

    public IMeetingTranscriptionQueue Queue { get; }

    /// <summary>Recording or processing (Swift <c>isStateInProgress</c>): the other modes refuse to start.</summary>
    public bool IsActive => Controller.State is MeetingState.Recording or MeetingState.Processing;

    /// <summary>Launch, after the library loaded: a meeting a killed process left behind becomes "Needs processing".</summary>
    public async Task PromoteOrphansAsync()
    {
        try
        {
            var ids = await Recovery.PromoteOrphanedInProgressMeetingsAsync(Controller.RecordingId);
            Log.App.Info($"orphaned meetings promoted count={ids.Count}");
        }
        catch (Exception ex)
        {
            Log.App.Error($"orphaned meeting promotion failed {Log.Error(ex)}");
        }
    }

    /// <summary>Ctrl+Alt+M, Ctrl+Alt+B and Esc ×3 while a meeting records. False when the gesture is not the meeting's.</summary>
    public bool HandleGesture(GestureEvent gesture, string escapeKeyName)
    {
        switch (gesture.Kind)
        {
            case GestureKind.Meeting:
                Toggle();
                return true;
            case GestureKind.MeetingTranslation: // P6 S2
                ToggleTranslation();
                return true;
            case GestureKind.AddChapter:
                Controller.AddChapter();
                return true;
            case GestureKind.CancelProgress when Controller.State == MeetingState.Recording:
                Controller.ShowEscapeProgress(gesture.A, gesture.B, escapeKeyName);
                return true;
            case GestureKind.Cancel when Controller.State == MeetingState.Recording:
                Run(() => Controller.CancelFromEscapeAsync(gesture.Flag), "escape");
                return true;
            default:
                return false;
        }
    }

    /// <summary>Tray, tile, Ctrl+Alt+M: idle → start, recording → stop, processing → cancel.</summary>
    public void Toggle() => Run(Controller.ToggleAsync, "toggle");

    /// <summary>P6 S2: Translate meeting tile, tray, shortcut: idle → start, recording → stop, processing → cancel.</summary>
    public void ToggleTranslation() => Run(() => Controller.ToggleAsync(new MeetingStartRequest(MeetingKind.Translation)), "toggle translation");

    /// <summary>P6 S2: Between, while a Translate meeting records.</summary>
    public void ChangeTranslationPair(TranslationLanguagePair pair) => Run(() => Controller.ChangeTranslationPairAsync(pair), "translation pair");

    public void Dispose()
    {
        if (IsActive)
        {
            // The audio stays: the in-progress folder is recovered at the next launch.
            Log.App.Warning($"exit while a meeting is active state={Controller.State}");
        }

        Windows.System.Power.PowerManager.PowerSupplyStatusChanged -= powerSourceChanged;
        power.Dispose();
        callDetection.Dispose(); // P6 S3
    }

    private static async void Run(Func<Task> action, string source)
    {
        try
        {
            await action();
        }
        catch (Exception ex)
        {
            Log.App.Error($"meeting {Log.Public(source)} failed {Log.Error(ex)}");
        }
    }


    // P6 S1: "On battery" (spec 11 section 2.2): a battery is present and no charger is plugged in.
    private static bool IsOnBattery()
    {
        try
        {
            return Windows.System.Power.PowerManager.BatteryStatus != Windows.System.Power.BatteryStatus.NotPresent
                && Windows.System.Power.PowerManager.PowerSupplyStatus == Windows.System.Power.PowerSupplyStatus.NotPresent;
        }
        catch (Exception ex)
        {
            Log.App.Warning($"power status unavailable {Log.Error(ex)}");
            return false;
        }
    }



    private sealed class Delivery(IDictationDelivery inner) : IMeetingDelivery
    {
        public int? ForegroundProcessId() => inner.ForegroundProcessId();

        public Task<DeliveryOutcome> CopyAndPasteAsync(string text, bool paste, int? targetProcessId, CancellationToken cancellationToken) =>
            inner.CopyAndPasteAsync(text, paste, targetProcessId, cancellationToken);
    }

    /// <summary>One engine flag arms Esc ×3 while a meeting records; Ctrl+Alt+B only while the chapter key is registered
    /// (P6 S2: a Translate meeting arms Esc ×3 alone).</summary>
    private sealed class HookKeyboard(Func<KeyboardHook?> hook) : IMeetingKeyboardHooks
    {
        private bool escape;
        private bool chapter;

        public void ActivateEscapeCancel() => Set(escape: true, chapter);

        public void DeactivateEscapeCancel() => Set(escape: false, chapter);

        public void RegisterChapterHotkey() => Set(escape, chapter: true);

        public void UnregisterChapterHotkey() => Set(escape, chapter: false);

        private void Set(bool escape, bool chapter)
        {
            this.escape = escape;
            this.chapter = chapter;
            if (hook() is { } h)
            {
                h.Invoke(() =>
                {
                    h.Engine.SetChapterSuppressed(!chapter);
                    h.Engine.SetMeetingRecording(escape || chapter);
                });
            }
        }
    }

    private sealed class Host(Func<bool> isAnotherRecordingActive) : IMeetingHost
    {
        public bool IsAnotherRecordingActive => isAnotherRecordingActive();

        public void BeginKeepAwake() => KeepAwake.Begin();

        public void EndKeepAwake() => KeepAwake.End();
    }
}
