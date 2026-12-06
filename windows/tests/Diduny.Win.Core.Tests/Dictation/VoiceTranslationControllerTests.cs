using Diduny.Win.Core.Dictation;
using Diduny.Win.Core.Library;
using Diduny.Win.Core.Net;
using Diduny.Win.Core.Realtime;
using Diduny.Win.Core.Tests.Library;
using Diduny.Win.Core.Tests.TestSupport;

namespace Diduny.Win.Core.Tests.Dictation;

// Port of: the voice translation flow of AppDelegate+TranslationRecording (spec 02 sections 1.A, 2.1, 4) against the
// fakes of every port. The Swift suite has no flow tests for it (only VoiceTranslationTests: the accumulator, in
// RealtimeAccumulatorTests, and the output picker, P5); these follow the spec's start, stop and cancel orders.
public sealed class VoiceTranslationControllerTests : LibraryTestBase
{
    private readonly FakeMicrophone mic = new();
    private readonly FakeDelivery delivery = new();
    private readonly FakeFeedback feedback = new();
    private readonly FakeKeyboard keyboard = new();
    private readonly FakeHost host = new();
    private readonly FakeSettings settings = new();
    private readonly FakeTranslationSettings translation = new() { TargetLanguage = "uk", LanguageHints = ["en", "uk"] };
    private readonly FakeCloud cloud = new();
    private readonly FakeDelays delays = new();
    private readonly ManualScheduler scheduler = new();
    private readonly RecordingsLibrary library;
    private readonly RecoveryStateManager recovery;
    private readonly DictationController controller;

    public VoiceTranslationControllerTests()
    {
        library = new RecordingsLibrary(Paths, Options());
        recovery = new RecoveryStateManager(Paths);
        controller = new DictationController(new DictationControllerDependencies
        {
            Mode = DictationMode.Translation,
            Translation = translation,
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
        });
    }

    private async Task StartAsync(string? target = null)
    {
        await library.LoadAsync(TestContext.Current.CancellationToken);
        await controller.ToggleAsync(target);
        Assert.Equal(DictationState.Recording, controller.State);
    }

    private void Speak()
    {
        for (var i = 0; i < 5; i++)
        {
            mic.Emit(Pcm.Speech());
        }
    }

    private static RealtimeToken Translated(string text, string language = "uk") =>
        new(text, isFinal: true, language: language, translationStatus: "translation");

    [Fact]
    public async Task Start_connects_one_way_with_the_pair_hints_and_no_cleanup()
    {
        await StartAsync();

        var options = cloud.Session.Options!;
        Assert.Equal(new RealtimeTranslationConfig.OneWay("uk"), options.Translation);
        Assert.Equal(["en", "uk"], options.LanguageHints);
        Assert.True(options.StrictLanguageHints);
        Assert.False(options.EnableSpeakerDiarization);
        Assert.Null(options.CleanupFillerWords);
        Assert.Equal("uk", controller.TranslationTargetLanguage);
        Assert.True(keyboard.EscapeActive);
        Assert.True(keyboard.ForceSubmitActive);
        var state = recovery.LoadState()!;
        Assert.Equal(RecoveryRecordingType.Translation, state.RecordingType);
        Assert.Equal("uk", state.TranslationTargetLanguage);
        Assert.Equal(["en", "uk"], state.TranslationLanguageHints!);
    }

    [Fact]
    public async Task Tile_target_is_for_one_recording_then_settings_again()
    {
        await StartAsync("pl");
        Assert.Equal(new RealtimeTranslationConfig.OneWay("pl"), cloud.Session.Options!.Translation);
        await controller.CancelAsync();

        await controller.ToggleAsync();

        Assert.Equal(new RealtimeTranslationConfig.OneWay("uk"), cloud.Session.Options!.Translation);
    }

    [Fact]
    public async Task No_hints_are_not_strict()
    {
        translation.LanguageHints = [];
        await StartAsync();

        Assert.Empty(cloud.Session.Options!.LanguageHints);
        Assert.False(cloud.Session.Options!.StrictLanguageHints);
    }

    [Fact]
    public async Task Realtime_translation_is_cleaned_commas_formatted_pasted_and_saved()
    {
        await StartAsync();
        cloud.Session.Emit(
            new RealtimeToken("Good morning", isFinal: true, language: "en", translationStatus: "original"),
            Translated("Доброго ранку; як справи кома"));
        cloud.Clean = (text, _) => Task.FromResult(text);

        await controller.ToggleAsync();

        // Semicolons become commas, chat formatting applies, spoken commands do not ("кома" stays a word).
        const string expected = "доброго ранку, як справи кома";
        Assert.Equal(DictationState.Success, controller.State);
        Assert.Equal(expected, controller.LastTranscription);
        Assert.Equal([(expected, true, (int?)4242)], delivery.Deliveries);
        Assert.Empty(cloud.Uploads);
        var row = Assert.Single(library.Items);
        Assert.Equal(RecordingType.Translation, row.Type);
        Assert.Equal("uk", row.TranslationTargetLanguageCode);
        Assert.Equal(expected, row.TranscriptionText);
        Assert.Null(recovery.LoadState());
        Assert.Equal(1, feedback.Sounds);

        delays.ReleaseAll();
        Assert.Equal(DictationState.Idle, controller.State);
        Assert.Contains(TimeSpan.FromSeconds(1.5), delays.Requested);
    }

    [Fact]
    public async Task Speech_already_in_the_target_language_is_kept()
    {
        await StartAsync();
        cloud.Session.Emit(
            new RealtimeToken("Привіт ", isFinal: true, language: "uk", translationStatus: "none"),
            Translated("світе"));
        cloud.Clean = (text, _) => Task.FromResult(text);

        await controller.ToggleAsync();

        Assert.Equal("привіт світе", controller.LastTranscription);
    }

    [Fact]
    public async Task Empty_realtime_text_uses_the_http_translation_and_the_full_clean()
    {
        await StartAsync("de");
        Speak();
        cloud.Clean = (text, _) => Task.FromResult(text);

        await controller.ToggleAsync();

        var (target, hints) = cloud.Translations.Single();
        Assert.Equal("de", target);
        Assert.Equal(["en", "uk"], hints);
        Assert.Equal(["http translation"], cloud.CleanCalls);
        Assert.Equal([TranscriptCleanupService.DefaultTimeout], cloud.CleanTimeouts);
        Assert.Equal("http translation", controller.LastTranscription);
        Assert.Equal("de", Assert.Single(library.Items).TranslationTargetLanguageCode);
    }

    [Fact]
    public async Task Live_panel_shows_only_the_translation_output()
    {
        await StartAsync();
        cloud.Session.Emit(
            new RealtimeToken("Good morning", isFinal: true, language: "en", translationStatus: "original"),
            Translated("Доброго ранку"),
            new RealtimeToken(" як", isFinal: false, language: "uk", translationStatus: "translation"),
            new RealtimeToken(" how", isFinal: false, language: "en", translationStatus: "original"));
        scheduler.Advance(0.1);

        Assert.Equal(("Доброго ранку", " як"), feedback.LiveText.Single());
    }

    [Fact]
    public async Task Error_saves_the_audio_as_a_translation_row_without_text()
    {
        await StartAsync();
        Speak();
        cloud.Translate = (_, _) => throw new TranscriptionException(TranscriptionError.ApiError, 500);

        await controller.ToggleAsync();

        Assert.Equal(DictationState.Error, controller.State);
        var row = Assert.Single(library.Items);
        Assert.Equal(RecordingType.Translation, row.Type);
        Assert.Equal("uk", row.TranslationTargetLanguageCode);
        Assert.Null(row.TranscriptionText);

        delays.ReleaseAll();
        Assert.Equal(DictationState.Idle, controller.State);
        Assert.Contains(TimeSpan.FromSeconds(2.0), delays.Requested);
    }

    [Fact]
    public async Task Escape_cancel_keeps_the_audio_as_a_translation_row()
    {
        await StartAsync("pl");
        Speak();

        await controller.CancelFromEscapeAsync(keepAudio: true);

        Assert.Equal(DictationState.Idle, controller.State);
        var row = Assert.Single(library.Items);
        Assert.Equal(RecordingType.Translation, row.Type);
        Assert.Equal("pl", row.TranslationTargetLanguageCode);
        Assert.Equal(DictationMessageKeys.CancelledAndSaved, feedback.Infos.Single().Key);
        Assert.Empty(delivery.Deliveries);
    }

    [Fact]
    public async Task Force_submit_stops_and_sends_the_key_after_the_paste()
    {
        await StartAsync();
        cloud.Session.Emit(Translated("Привіт"));

        await controller.ForceSubmitAsync();

        Assert.Equal(DictationState.Success, controller.State);
        Assert.Equal([(int?)4242], delivery.Submits);
    }

    [Fact]
    public async Task No_speech_gate_cancels_without_saving()
    {
        var gated = new DictationController(new DictationControllerDependencies
        {
            Mode = DictationMode.Translation,
            Translation = translation,
            Microphone = mic,
            Delivery = delivery,
            Feedback = feedback,
            Keyboard = keyboard,
            Host = host,
            Settings = settings,
            Cloud = cloud,
            Library = library,
            Recovery = recovery,
            Scheduler = new ManualScheduler(),
            Delay = delays.Delay,
            Clock = Clock,
            NoSpeechGateBytes = 3200 * 4,
        });
        await library.LoadAsync(TestContext.Current.CancellationToken);
        await gated.ToggleAsync();

        for (var i = 0; i < 5; i++)
        {
            mic.Emit(Pcm.Silence());
        }

        Assert.Equal(DictationState.Idle, gated.State);
        Assert.Empty(library.Items);
        Assert.Contains(DictationMessageKeys.NoSpeechDetected, feedback.InfoKeys);
    }

    [Fact]
    public async Task Another_mode_active_blocks_the_start()
    {
        host.IsAnotherModeActive = true;
        await library.LoadAsync(TestContext.Current.CancellationToken);

        await controller.ToggleAsync();

        Assert.Equal(DictationState.Idle, controller.State);
        Assert.Equal(0, mic.Starts);
        Assert.Equal(DictationMessageKeys.StopCurrentRecordingFirst, Assert.Single(feedback.Infos).Key);
    }

    [Fact]
    public async Task Missing_translation_settings_throw_at_start()
    {
        var broken = new DictationController(new DictationControllerDependencies
        {
            Mode = DictationMode.Translation,
            Microphone = mic,
            Delivery = delivery,
            Feedback = feedback,
            Keyboard = keyboard,
            Host = host,
            Settings = settings,
            Cloud = cloud,
            Library = library,
            Recovery = recovery,
            Scheduler = new ManualScheduler(),
        });

        await Assert.ThrowsAsync<InvalidOperationException>(() => broken.ToggleAsync());
    }

    [Fact]
    public void Panel_presenter_sets_the_translation_mode()
    {
        var panel = new ModePanel();
        var presenter = new DictationPanelPresenter(panel, () => DeliveryOutcome.Pasted, () => "uk");
        var voice = new DictationPanelPresenter(panel, () => DeliveryOutcome.Pasted);

        presenter.ShowState(DictationState.Processing, null, null);
        Assert.Equal("uk", panel.Target);
        voice.ShowState(DictationState.Processing, null, null);
        Assert.Null(panel.Target);
    }

    private sealed class ModePanel : IDictationPanel
    {
        public string? Target { get; private set; } = "unset";

        public void SetTranslationTarget(string? languageCode) => Target = languageCode;

        public void ShowProcessing()
        {
        }

        public void ShowRecording()
        {
        }

        public void ShowLiveText(string finalText, string provisionalText)
        {
        }

        public void SetLevel(float level)
        {
        }

        public void SetReconnecting(bool reconnecting)
        {
        }

        public void ShowSuccess(string text, bool pasted)
        {
        }

        public void ShowError(DictationMessage message)
        {
        }

        public void ShowSignInNotice()
        {
        }

        public void ShowInfo(DictationMessage message)
        {
        }

        public void ShowToast(DictationMessage message)
        {
        }

        public void SetMicFallbackWarning(string? deviceName)
        {
        }

        public void SetIdle()
        {
        }

        public void PlayCompletionSound()
        {
        }
    }
}
