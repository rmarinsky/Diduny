using Diduny.Win.Core.Dictation;
using Diduny.Win.Core.Languages;
using Diduny.Win.Core.Logging;
using Diduny.Win.Core.Meetings;
using Diduny.Win.Core.Meetings.Translation;
using Diduny.Win.Core.Settings;
using Diduny.Win.EdgePanel;
using Diduny.Win.Native.Audio;
using Diduny.Win.Native.Clipboard;
using Diduny.Win.Native.Input;
using Diduny.Win.Native.Shell;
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
        Queue = new CloudMeetingTranscriptionQueue(dictation.Library, dictation.Transcription, () => settings.SpeechLanguageHints, Post, dictation.UserContext); // P5 S2: vocabulary

        // P6 S2: Translate meeting: its services, and its after-Stop queue around the meeting queue (recovery too).
        var translation = new MeetingTranslationServices(
            settings, dictation.Engines, dictation.Auth, dictation.Transcription,
            (text, target, ct) => dictation.TranslationClient.TranslateAsync(text, "auto", target, null, ct), dictation.UserContext);
        var translationQueue = new MeetingTranslationQueue(Queue, dictation.Library, translation.RunnerFor, translation.RecoveryJob, Post);
        translation.Queue = translationQueue;
        Queue = translationQueue;
        Recovery = new MeetingRecoveryService(dictation.Library, store, Queue);
        var delivery = new TrackingDelivery(new DictationDelivery());
        power = new PowerEvents();
        Controller = new MeetingController(new MeetingControllerDependencies
        {
            AudioSources = new WasapiMeetingAudioSources(),
            Power = power,
            Cloud = new CloudMeetingServices(dictation.Auth, dictation.Cleanup, dictation.RealtimeClients, dictation.UserContext), // P5 S2: vocabulary
            Queue = Queue,
            Delivery = new Delivery(delivery),
            Feedback = new EdgeTranslateMeetingFeedback( // P6 S2
                new EdgeMeetingFeedback(panel, strings, showToast, () => Controller!, () => delivery.LastOutcome),
                panel,
                () => settings.OfferedTranslationPairs,
                () => settings.MeetingTranslationShowOriginal),
            Keyboard = new HookKeyboard(hook),
            Host = new Host(() => DictationComposition.IsInProgress(dictation.Controller) || DictationComposition.IsInProgress(dictation.Translation)),
            Settings = new SettingsStoreMeetingSettings(settings, dictation.DictationSettings),
            Library = dictation.Library,
            Store = store,
            Recovery = dictation.RecoveryState,
            Scheduler = new DispatcherDelayScheduler(dispatcher),
            Post = Post,
        })
        {
            TranslationServices = translation, // P6 S2
        };
        dictation.Recordings.MeetingRecovery = Recovery;
        dictation.Recordings.MeetingQueue = Queue;
        panel.MeetingToggleRequested += Toggle;
        panel.TranslateMeetingToggleRequested += ToggleTranslation; // P6 S2
        panel.TranslateMeetingPairChosen += ChangeTranslationPair; // P6 S2
        panel.TranslateMeetingShowOriginalChanged += show => settings.MeetingTranslationShowOriginal = show; // P6 S2
        void UpdateTranslateMeetingTile() => panel.SetTranslateMeetingTile(translation.Route(null).EngineId, translation.ResolvePair()); // P6 S2
        UpdateTranslateMeetingTile(); // P6 S2
        settings.Changed += _ => dispatcher.TryEnqueue(UpdateTranslateMeetingTile); // P6 S2
    }

    public MeetingController Controller { get; }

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

        power.Dispose();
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
