using Diduny.Win.Core.Dictation;
using Diduny.Win.Core.Engines;
using Diduny.Win.Core.Logging;
using Diduny.Win.Core.Meetings;
using Diduny.Win.Core.Meetings.Detection;
using Diduny.Win.Core.Net;
using Diduny.Win.Core.Settings;
using Diduny.Win.EdgePanel;
using Diduny.Win.Native.Meetings;
using Diduny.Win.Services;
using Microsoft.UI.Dispatching;

namespace Diduny.Win.Meetings;

/// <summary>
/// P6 S3 (spec 11 section 7), composed: the call detector (<see cref="MeetingJoinMonitor"/> over
/// <see cref="CallSnapshotSource"/>, woken by <see cref="CallScanWakeups"/>), the edge panel prompt, the call-ended
/// offer and the Modes setting. It runs only while "Suggest recording" is on. No business logic. UI thread.
/// <para>Privacy: window titles and process paths stay in memory inside the scan; nothing here logs them.</para>
/// </summary>
internal sealed class CallDetectionComposition : IDisposable
{
    private static readonly TimeSpan BackInCallHold = TimeSpan.FromSeconds(3);

    private readonly DispatcherQueue dispatcher;
    private readonly SettingsStore settings;
    private readonly MeetingController controller;
    private readonly CallEndedWindow offer;
    private readonly CallPromptCoordinator coordinator;
    private CallScanWakeups? wakeups;

    public CallDetectionComposition(
        DispatcherQueue dispatcher,
        SettingsStore settings,
        Localizer strings,
        EdgePanelController panel,
        DictationComposition dictation,
        MeetingController controller,
        Func<bool> isMeetingActive)
    {
        this.dispatcher = dispatcher;
        this.settings = settings;
        this.controller = controller;
        Monitor = new MeetingJoinMonitor(CallSnapshotSource.CaptureAsync, () => settings.MeetingSuggestionsEnabled);
        offer = new CallEndedWindow(strings);
        var host = new Host(dictation, controller, isMeetingActive);
        var surface = new Surface(panel, strings, settings, dictation.Engines);
        coordinator = new CallPromptCoordinator(host, surface, offer, on => settings.MeetingSuggestionsEnabled = on);

        Monitor.Detected += detected => dispatcher.TryEnqueue(() => coordinator.Handle(detected));
        panel.PromptSegmentPicked += coordinator.SelectSegment;
        panel.PromptEnginePicked += coordinator.SelectEngine;
        panel.PromptNotNowRequested += coordinator.NotNow;
        panel.PromptStartRequested += () => Run(coordinator.StartAsync);
        panel.PromptKeepSuggestingChanged += coordinator.SetSuggestionsEnabled;
        controller.StateChanged += state => RecordingStateChanged(state == MeetingState.Recording);
        dictation.Controller.StateChanged += state => RecordingStateChanged(state == DictationState.Recording);
        dictation.Translation.StateChanged += state => RecordingStateChanged(state == DictationState.Recording);
        settings.Changed += key =>
        {
            if (key == SettingsStore.Keys.MeetingSuggestionsEnabled)
            {
                dispatcher.TryEnqueue(Apply);
            }
        };
        Apply();
    }

    /// <summary>The detector. It is also the <see cref="ICallActivity"/> the silence hold can read (S1 wires it).</summary>
    public MeetingJoinMonitor Monitor { get; }

    public void Dispose()
    {
        wakeups?.Dispose();
        wakeups = null;
        Monitor.Dispose();
        offer.Dispose();
    }

    private void Apply()
    {
        if (settings.MeetingSuggestionsEnabled)
        {
            if (!Monitor.IsRunning)
            {
                Monitor.Start();
                wakeups ??= new CallScanWakeups(Monitor.RequestPoll);
            }

            return;
        }

        wakeups?.Dispose();
        wakeups = null;
        Monitor.Stop();
        coordinator.DetectorStopped();
    }

    private void RecordingStateChanged(bool recording)
    {
        if (recording)
        {
            dispatcher.TryEnqueue(coordinator.RecordingStarted);
        }
    }

    private static async void Run(Func<Task> action)
    {
        try
        {
            await action();
        }
        catch (Exception ex)
        {
            Log.App.Error($"meeting prompt start failed {Log.Error(ex)}");
        }
    }

    private sealed class Host(DictationComposition dictation, MeetingController controller, Func<bool> isMeetingActive) : ICallPromptHost
    {
        public bool IsAnyRecordingInProgress =>
            isMeetingActive() || DictationComposition.IsInProgress(dictation.Controller) || DictationComposition.IsInProgress(dictation.Translation);

        public bool IsMeetingRecording => controller.State == MeetingState.Recording;

        public Guid? MeetingRecordingId => controller.RecordingId;

        public bool CanOfferCloud => UsageService.CanOfferCloudTranscription(dictation.Auth.IsLoggedIn, null);

        public bool IsLocalReady =>
            dictation.Engines.Readiness(PromptDefaults().Engine(MeetingSegment.ThisPc), SttJob.Meeting).State == EngineReadinessState.Ready;

        public MeetingPromptDefaults PromptDefaults() => MeetingPromptDefaults.From(dictation.Engines.Modes);

        public Task StartMeetingAsync(MeetingStartRequest request) => controller.StartAsync(request);

        // Stop of the meeting that records now (the coordinator checked the recording id).
        public Task StopMeetingAsync() => controller.ToggleAsync();
    }

    private sealed class Surface(EdgePanelController panel, Localizer strings, SettingsStore settings, TranscriptionEngines engines) : ICallPromptSurface
    {
        public void ShowPrompt(MeetingSuggestion suggestion) =>
            panel.ShowMeetingPrompt(
                suggestion,
                PromptEngineField.For(suggestion.SelectedSegment, suggestion.Engine, id => engines.Readiness(id, SttJob.Meeting)),
                settings.MeetingSuggestionsEnabled);

        public void ClosePrompt() => panel.CloseMeetingPrompt();

        public void ShowBackInCall() => panel.ShowInfo(strings["Prompt_BackInCall"], BackInCallHold);
    }
}
