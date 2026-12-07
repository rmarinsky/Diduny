using Diduny.Win.Core.Dictation;
using Diduny.Win.Core.Library;
using Diduny.Win.Core.Realtime;
using Diduny.Win.Core.Tests.Library;
using Diduny.Win.Core.Tests.TestSupport;

namespace Diduny.Win.Core.Tests.Dictation;

/// <summary>Gesture → controller routing (DictationGestureRouter) against the controller on fakes.</summary>
public sealed class DictationGestureRouterTests : LibraryTestBase
{
    private readonly FakeMicrophone mic = new();
    private readonly FakeDelivery delivery = new();
    private readonly FakeFeedback feedback = new();
    private readonly FakeKeyboard keyboard = new();
    private readonly FakeSettings settings = new();
    private readonly FakeCloud cloud = new();
    private readonly FakeDelays delays = new();
    private readonly RecordingsLibrary library;
    private readonly DictationController controller;
    private readonly DictationGestureRouter router;

    public DictationGestureRouterTests()
    {
        library = new RecordingsLibrary(Paths, Options());
        controller = new DictationController(new DictationControllerDependencies
        {
            Microphone = mic,
            Delivery = delivery,
            Feedback = feedback,
            Keyboard = keyboard,
            Host = new FakeHost(),
            Settings = settings,
            Cloud = cloud,
            Library = library,
            Recovery = new RecoveryStateManager(Paths),
            Scheduler = new ManualScheduler(),
            Delay = delays.Delay,
            Clock = Clock,
        });
        router = new DictationGestureRouter(controller, () => "Esc");
    }

    private async Task LoadAsync() => await library.LoadAsync(TestContext.Current.CancellationToken);

    private void Speak()
    {
        for (var i = 0; i < 5; i++)
        {
            mic.Emit(Pcm.Speech());
        }
    }

    [Fact]
    public async Task Hold_start_then_hold_stop_records_and_delivers()
    {
        await LoadAsync();
        await router.HandleAsync(DictationGesture.HoldStart);
        Assert.Equal(DictationState.Recording, controller.State);
        Speak();
        cloud.Session.Emit(new RealtimeToken("Hello there.", isFinal: true));
        cloud.Clean = (text, _) => Task.FromResult(text);

        await router.HandleAsync(DictationGesture.HoldStop);

        Assert.Equal(DictationState.Success, controller.State);
        Assert.Equal("hello there", Assert.Single(delivery.Deliveries).Text);
        Assert.Single(library.Items);
    }

    [Fact]
    public async Task Hold_start_while_not_idle_is_ignored()
    {
        await LoadAsync();
        await router.HandleAsync(DictationGesture.Toggle);
        await router.HandleAsync(DictationGesture.HoldStart);

        Assert.Equal(DictationState.Recording, controller.State);
        Assert.Equal(1, mic.Starts);
    }

    [Fact]
    public async Task Toggle_twice_starts_then_stops()
    {
        await LoadAsync();
        await router.HandleAsync(DictationGesture.Toggle);
        Assert.Equal(DictationState.Recording, controller.State);
        Speak();
        cloud.Session.Emit(new RealtimeToken("One two.", isFinal: true));

        await router.HandleAsync(DictationGesture.Toggle);

        Assert.Equal(DictationState.Success, controller.State);
        Assert.Single(delivery.Deliveries);
    }

    [Fact]
    public async Task Hold_abort_cancels_without_audio_or_paste()
    {
        await LoadAsync();
        await router.HandleAsync(DictationGesture.HoldStart);
        Speak();

        await router.HandleAsync(DictationGesture.HoldAbort);

        Assert.Equal(DictationState.Idle, controller.State);
        Assert.Empty(delivery.Deliveries);
        Assert.Empty(library.Items);
        Assert.Equal(1, mic.Cancels);
        Assert.Empty(feedback.Infos);
        Assert.Contains("handsFree", keyboard.Calls);
    }

    [Fact]
    public async Task Hold_abort_during_the_start_cancels_the_start()
    {
        await LoadAsync();
        mic.PendingStart = new TaskCompletionSource<MicrophoneStartResult>();
        var start = router.HandleAsync(DictationGesture.HoldStart);
        Assert.Equal(DictationState.Processing, controller.State);

        await router.HandleAsync(DictationGesture.HoldAbort);
        await start;

        Assert.Equal(DictationState.Idle, controller.State);
        Assert.Empty(library.Items);
    }

    [Fact]
    public async Task Hold_abort_while_idle_does_nothing()
    {
        await LoadAsync();
        await router.HandleAsync(DictationGesture.HoldAbort);

        Assert.Equal(DictationState.Idle, controller.State);
        Assert.Empty(feedback.States);
    }

    [Fact]
    public async Task Escape_progress_shows_the_hint_with_the_key_name()
    {
        await LoadAsync();
        await router.HandleAsync(DictationGesture.Toggle);

        await router.HandleAsync(DictationGesture.EscapeProgress, pressCount: 1, requiredPressCount: 3);

        var info = Assert.Single(feedback.Infos);
        Assert.Equal(DictationMessageKeys.EscapeProgressMany, info.Key);
        Assert.Equal(["Esc", 2], info.Arguments);
    }

    [Theory]
    [InlineData(true, DictationMessageKeys.CancelledAndSaved, 1)]
    [InlineData(false, DictationMessageKeys.Cancelled, 0)]
    public async Task Escape_cancels_and_keeps_the_audio_by_setting(bool keepAudio, string message, int rows)
    {
        settings.EscapeCancelSaveAudio = keepAudio;
        await LoadAsync();
        await router.HandleAsync(DictationGesture.Toggle);
        Speak();

        await router.HandleAsync(DictationGesture.Escape, keepAudio: keepAudio);

        Assert.Equal(DictationState.Idle, controller.State);
        Assert.Equal(message, feedback.Infos[^1].Key);
        Assert.Equal(rows, library.Items.Count);
        Assert.Empty(delivery.Deliveries);
    }

    [Fact]
    public async Task Escape_while_idle_does_nothing()
    {
        await LoadAsync();
        await router.HandleAsync(DictationGesture.Escape, keepAudio: true);

        Assert.Empty(feedback.Infos);
        Assert.Empty(library.Items);
    }

    [Fact]
    public async Task Force_submit_stops_and_sends_the_submit_key_after_the_paste()
    {
        await LoadAsync();
        await router.HandleAsync(DictationGesture.Toggle);
        Speak();
        cloud.Session.Emit(new RealtimeToken("Send it.", isFinal: true));

        await router.HandleAsync(DictationGesture.ForceSubmit);

        Assert.Equal(DictationState.Success, controller.State);
        Assert.Equal([(int?)4242], delivery.Submits);
    }
}

/// <summary>The edge panel mapping of the dictation feedback (DictationPanelPresenter).</summary>
public sealed class DictationPanelPresenterTests
{
    private readonly FakePanel panel = new();
    private DeliveryOutcome? outcome = DeliveryOutcome.Pasted;

    private DictationPanelPresenter Presenter() => new(panel, () => outcome);

    [Fact]
    public void Recording_processing_success_show_live_then_the_pasted_card()
    {
        var presenter = Presenter();
        presenter.ShowState(DictationState.Processing, null, null);
        presenter.ShowState(DictationState.Recording, null, null);
        presenter.ShowState(DictationState.Processing, null, null);
        presenter.ShowState(DictationState.Success, null, "hi");
        presenter.ShowState(DictationState.Idle, null, null);

        Assert.Equal(["processing", "recording", "processing", "success:hi:True"], panel.Calls);
    }

    [Theory]
    [InlineData(DeliveryOutcome.Copied)]
    [InlineData(DeliveryOutcome.ForegroundChanged)]
    [InlineData(DeliveryOutcome.CopiedOnlyElevated)]
    public void A_text_that_was_not_pasted_shows_the_copied_card(DeliveryOutcome delivered)
    {
        outcome = delivered;
        Presenter().ShowState(DictationState.Success, null, "x");

        Assert.Equal(["success:x:False"], panel.Calls);
    }

    [Fact]
    public void Idle_after_recording_folds_the_panel()
    {
        var presenter = Presenter();
        presenter.ShowState(DictationState.Processing, null, null);
        presenter.ShowState(DictationState.Recording, null, null);
        presenter.ShowState(DictationState.Idle, null, null);

        Assert.Equal("idle", panel.Calls[^1]);
    }

    [Fact]
    public void Signed_out_error_shows_the_sign_in_notice()
    {
        var presenter = Presenter();
        presenter.ShowState(DictationState.Error, new DictationMessage(DictationMessageKeys.SignInRequired), null);
        presenter.ShowState(DictationState.Idle, null, null);

        Assert.Equal(["signin"], panel.Calls);
    }

    [Fact]
    public void Other_errors_show_the_message()
    {
        Presenter().ShowState(DictationState.Error, new DictationMessage(DictationMessageKeys.NetworkError), null);

        Assert.Equal(["error:" + DictationMessageKeys.NetworkError], panel.Calls);
    }

    [Fact]
    public void Elevated_paste_message_is_a_toast_other_infos_go_to_the_panel()
    {
        var presenter = Presenter();
        presenter.ShowInfo(DictationMessages.PasteElevated);
        presenter.ShowInfo(DictationMessages.NoSpeechDetected);

        Assert.Equal(["toast:" + DictationMessageKeys.PasteElevated, "info:" + DictationMessageKeys.NoSpeechDetected], panel.Calls);
    }

    [Fact]
    public void Warning_line_carries_the_fallback_device_and_clears()
    {
        var presenter = Presenter();
        presenter.ShowWarning(new DictationMessage(DictationMessageKeys.MicrophoneFallback, null, ["USB Mic"]));
        presenter.ShowWarning(null);

        Assert.Equal(["mic:USB Mic", "mic:"], panel.Calls);
    }

    [Fact]
    public void Reconnecting_status_sets_and_clears_the_flag()
    {
        var presenter = Presenter();
        presenter.ShowConnectionStatus(RealtimeConnectionStatus.Reconnecting(1));
        presenter.ShowConnectionStatus(RealtimeConnectionStatus.Connected);
        presenter.ShowConnectionStatus(RealtimeConnectionStatus.Failed(RealtimeFailureReason.ProxyError));

        Assert.Equal(["reconnecting:True", "reconnecting:False", "reconnecting:False"], panel.Calls);
    }

    [Fact]
    public async Task Tracking_delivery_remembers_the_last_outcome()
    {
        var inner = new FakeDelivery { PasteOutcome = DeliveryOutcome.ForegroundChanged };
        var tracking = new TrackingDelivery(inner);
        Assert.Null(tracking.LastOutcome);

        await tracking.CopyAndPasteAsync("t", paste: true, 1, TestContext.Current.CancellationToken);

        Assert.Equal(DeliveryOutcome.ForegroundChanged, tracking.LastOutcome);
    }

    private sealed class FakePanel : IDictationPanel
    {
        public List<string> Calls { get; } = [];

        public void ShowProcessing() => Calls.Add("processing");

        public void ShowRecording() => Calls.Add("recording");

        public void ShowLiveText(string finalText, string provisionalText) => Calls.Add($"live:{finalText}|{provisionalText}");

        public void SetLevel(float level) => Calls.Add("level");

        public void SetReconnecting(bool reconnecting) => Calls.Add($"reconnecting:{reconnecting}");

        public void ShowSuccess(string text, bool pasted) => Calls.Add($"success:{text}:{pasted}");

        public void ShowError(DictationMessage message) => Calls.Add("error:" + message.Key);

        public void ShowSignInNotice() => Calls.Add("signin");

        public void ShowInfo(DictationMessage message) => Calls.Add("info:" + message.Key);

        public void ShowToast(DictationMessage message) => Calls.Add("toast:" + message.Key);

        public void SetMicFallbackWarning(string? deviceName) => Calls.Add(deviceName is null ? "mic:" : "mic:" + deviceName);

        /// <summary>The last mode set; not in <see cref="Calls"/>, so the call sequences stay readable.</summary>
        public string? TranslationTarget { get; private set; } = "unset";

        public void SetTranslationTarget(string? languageCode) => TranslationTarget = languageCode;

        public void SetIdle() => Calls.Add("idle");

        public void PlayCompletionSound() => Calls.Add("sound");
    }
}
