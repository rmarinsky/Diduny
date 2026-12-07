using Diduny.Win.Core.Dictation;
using Diduny.Win.Core.Logging;
using Diduny.Win.Core.Meetings;
using Diduny.Win.Core.Meetings.Speakers;
using Diduny.Win.Core.Processing;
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
    private readonly Meetings.CallDetectionComposition callDetection; // P6 S3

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
            Feedback = new EdgeMeetingFeedback(panel, strings, showToast, () => Controller!, () => delivery.LastOutcome),
            Keyboard = new HookKeyboard(hook),
            Host = new Host(() => DictationComposition.IsInProgress(dictation.Controller) || DictationComposition.IsInProgress(dictation.Translation)),
            Settings = new SettingsStoreMeetingSettings(settings, dictation.DictationSettings),
            Library = dictation.Library,
            Store = store,
            Recovery = dictation.RecoveryState,
            Scheduler = new DispatcherDelayScheduler(dispatcher),
            Post = Post,
            // P6 S4: the tray "Working on" rows and Me / Others after a local engine (spec 11 sections 6, 9).
            ProcessingBoard = Board,
            SpeakerLabeler = new MeetingSpeakerLabeler(dictation.Library.TracksPath, () => new SpeakerSideNames(strings["Speakers_Me"], strings["Speakers_Others"])),
        });
        dictation.Recordings.MeetingRecovery = Recovery;
        dictation.Recordings.MeetingQueue = Queue;
        panel.MeetingToggleRequested += Toggle;

        // P6 S3: call detection, the meeting prompt and the call-ended offer (spec 11 section 7).
        callDetection = new Meetings.CallDetectionComposition(dispatcher, settings, strings, panel, dictation, Controller, () => IsActive);
    }

    /// <summary>P6 S4: what the queues work on, for the tray "Working on" block.</summary>
    public ProcessingBoard Board { get; } = new();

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

    public void Dispose()
    {
        if (IsActive)
        {
            // The audio stays: the in-progress folder is recovered at the next launch.
            Log.App.Warning($"exit while a meeting is active state={Controller.State}");
        }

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

    private sealed class Delivery(IDictationDelivery inner) : IMeetingDelivery
    {
        public int? ForegroundProcessId() => inner.ForegroundProcessId();

        public Task<DeliveryOutcome> CopyAndPasteAsync(string text, bool paste, int? targetProcessId, CancellationToken cancellationToken) =>
            inner.CopyAndPasteAsync(text, paste, targetProcessId, cancellationToken);
    }

    /// <summary>One engine flag arms Ctrl+Alt+B and Esc ×3 while a meeting records.</summary>
    private sealed class HookKeyboard(Func<KeyboardHook?> hook) : IMeetingKeyboardHooks
    {
        public void ActivateEscapeCancel() => Set(true);

        public void DeactivateEscapeCancel() => Set(false);

        public void RegisterChapterHotkey() => Set(true);

        public void UnregisterChapterHotkey() => Set(false);

        private void Set(bool recording)
        {
            if (hook() is { } h)
            {
                h.Invoke(() => h.Engine.SetMeetingRecording(recording));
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
